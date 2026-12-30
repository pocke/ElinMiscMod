using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MiscMods;

internal enum CloudLoadKind
{
  Unchanged,
  Patched,
  Extracted,
  // cloud.zip cannot be read, and the folder was left as it is to be loaded.
  BrokenZip,
}

internal class CloudLoadResult
{
  internal CloudLoadKind Kind;
  internal int Written;
  internal int Deleted;
  internal Exception ZipError;
  internal Exception PatchError;
  internal Exception RecordError;
}

internal static class CloudLoadArchive
{
  private const string OriginName = "origin.txt";
  private const string OldName = "old";

  // Above this, writing files one by one is not clearly faster than extracting everything in parallel.
  private const int StaleLimit = 1000;

  private class Entry
  {
    internal int Index;
    internal string Path;
    internal bool IsDirectory;
    internal long Length;
    internal DateTime Modified;
    internal uint Crc;
  }

  // Unless the zip is broken, the folder ends up as after deleting it and extracting cloud.zip.
  // workRoot has to be on the same volume as folder.
  internal static CloudLoadResult Load(string folder, string workRoot, CloudSaveRecordStore records)
  {
    var root = CloudSaveFolder.Normalize(folder);
    workRoot = CloudSaveFolder.Normalize(workRoot);
    if (ContainsLink(new DirectoryInfo(root)))
    {
      throw new NotSupportedException("The save folder has a link in it");
    }

    var zip = Path.Combine(root, CloudSaveFolder.ZipName);
    var bytes = File.ReadAllBytes(zip);
    var sha = CloudSaveRecord.Sha256(bytes);

    var record = records.Load(root);
    Exception patchError = null;
    if (record != null && record.ZipSha256 == sha)
    {
      try
      {
        var patched = Patch(root, bytes, record, workRoot);
        if (patched != null)
        {
          CleanUp(workRoot, root, sha);
          return patched;
        }
      }
      catch (Exception e)
      {
        patchError = e;
      }
    }

    CloudLoadResult result;
    Dictionary<string, uint> crcs;
    try
    {
      result = Extract(root, bytes, workRoot, out crcs);
    }
    catch (Exception e) when (File.Exists(Path.Combine(root, "game.txt")))
    {
      if (!IsBroken(bytes))
      {
        throw;
      }
      var broken = new CloudLoadResult { Kind = CloudLoadKind.BrokenZip, ZipError = e };
      try
      {
        records.Delete(root);
      }
      catch (Exception recordError)
      {
        broken.RecordError = recordError;
      }
      return broken;
    }

    result.PatchError = patchError;
    try
    {
      var info = new FileInfo(zip);
      var scan = CloudSaveFolder.Scan(root);
      // Reading the files back would take as long as writing them: the virus scanner opens each new file.
      scan.Files.ForEach(f => f.Crc = crcs[f.Path]);
      records.Save(root, new CloudSaveRecord
      {
        ZipSize = info.Length,
        ZipTime = info.LastWriteTimeUtc.Ticks,
        ZipSha256 = sha,
        Files = scan.Files,
        Directories = scan.Directories,
      });
    }
    catch (Exception e)
    {
      result.RecordError = e;
    }
    CleanUp(workRoot, root, sha);
    return result;
  }

  internal static List<string> Recover(string workRoot, Action<Exception> onError = null)
  {
    var restored = new List<string>();
    if (!Directory.Exists(workRoot))
    {
      return restored;
    }

    foreach (var work in new DirectoryInfo(workRoot).GetDirectories().OrderByDescending(d => d.CreationTimeUtc))
    {
      try
      {
        var old = Path.Combine(work.FullName, OldName);
        var origin = Path.Combine(work.FullName, OriginName);
        if (!Directory.Exists(old) || !File.Exists(origin))
        {
          continue;
        }
        var folder = File.ReadAllText(origin);
        if (Directory.Exists(folder))
        {
          onError?.Invoke(new IOException($"{old} is kept because {folder} already exists"));
          continue;
        }
        Directory.Move(old, folder);
        restored.Add(folder);
        TryDelete(work.FullName);
      }
      catch (Exception e)
      {
        onError?.Invoke(e);
      }
    }
    return restored;
  }

  // Recover skips a work directory without origin.txt. Without this, a folder which was replaced
  // but could not be removed would come back after its world is deleted.
  internal static void Retire(string work)
  {
    try
    {
      File.Delete(Path.Combine(work, OriginName));
    }
    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
    {
    }
  }

  // Returns null without writing anything when extracting everything is faster.
  private static CloudLoadResult Patch(string root, byte[] bytes, CloudSaveRecord record, string workRoot)
  {
    var scan = CloudSaveFolder.Scan(root);
    var present = scan.Files.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
    var recorded = new HashSet<string>(record.Files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
    var recordedDirectories = new HashSet<string>(record.Directories, StringComparer.OrdinalIgnoreCase);
    var presentDirectories = new HashSet<string>(scan.Directories, StringComparer.OrdinalIgnoreCase);

    // A power failure can leave a file with the recorded size and time but without its content.
    var intact = record.Files
      .AsParallel()
      .Where(f => present.TryGetValue(f.Path, out var now)
        && now.Size == f.Size
        && Crc32.Compute(File.ReadAllBytes(Resolve(root, f.Path))) == f.Crc)
      .ToList();
    var intactPaths = new HashSet<string>(intact.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
    var stale = record.Files.Where(f => !intactPaths.Contains(f.Path)).ToList();
    if (stale.Count > StaleLimit)
    {
      return null;
    }

    var retimed = intact.Where(f => present[f.Path].Time != f.Time).ToList();
    var extraFiles = scan.Files.Where(f => !recorded.Contains(f.Path)).ToList();
    // A parent is shorter than its children, so this order deletes the children first.
    var extraDirectories = scan.Directories
      .Where(d => !recordedDirectories.Contains(d))
      .OrderByDescending(d => d.Length)
      .ToList();
    var missingDirectories = record.Directories.Where(d => !presentDirectories.Contains(d)).ToList();

    var result = new CloudLoadResult
    {
      Kind = CloudLoadKind.Unchanged,
      Written = stale.Count,
      Deleted = extraFiles.Count,
    };
    if (stale.Count + retimed.Count + extraFiles.Count + extraDirectories.Count + missingDirectories.Count == 0)
    {
      return result;
    }
    result.Kind = CloudLoadKind.Patched;

    foreach (var file in extraFiles)
    {
      File.Delete(Resolve(root, file.Path));
    }
    foreach (var directory in extraDirectories)
    {
      Directory.Delete(Resolve(root, directory));
    }
    foreach (var directory in missingDirectories)
    {
      Directory.CreateDirectory(Resolve(root, directory));
    }
    Parallel.ForEach(retimed, f => File.SetLastWriteTimeUtc(Resolve(root, f.Path), new DateTime(f.Time, DateTimeKind.Utc)));
    if (stale.Count == 0)
    {
      return result;
    }

    var work = Path.Combine(workRoot, Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(work);
    try
    {
      using var zip = new ZipArchive(new MemoryStream(bytes, writable: false));
      foreach (var file in stale)
      {
        var entry = zip.GetEntry(file.Path) ?? throw new InvalidDataException("Missing in the zip: " + file.Path);
        var tmp = Path.Combine(work, "file");
        ExtractTo(entry, tmp, file.Size, new DateTime(file.Time, DateTimeKind.Utc));
        var target = Resolve(root, file.Path);
        // File.Replace is several times slower. A load cut short here is repaired by the next one.
        File.Delete(target);
        File.Move(tmp, target);
      }
    }
    finally
    {
      TryDelete(work);
    }
    return result;
  }

  private static CloudLoadResult Extract(string root, byte[] bytes, string workRoot, out Dictionary<string, uint> crcs)
  {
    var work = Path.Combine(workRoot, Guid.NewGuid().ToString("N"));
    var fresh = Path.Combine(work, "new");
    var old = Path.Combine(work, OldName);
    try
    {
      var entries = ReadEntries(bytes);
      Directory.CreateDirectory(fresh);
      var files = entries.Where(e => !e.IsDirectory).OrderByDescending(e => e.Length).ToList();
      foreach (var entry in entries)
      {
        var path = Resolve(fresh, entry.Path);
        Directory.CreateDirectory(entry.IsDirectory ? path : Path.GetDirectoryName(path));
      }
      ExtractInParallel(bytes, files, fresh);
      var expected = ReadCrcs(bytes);
      var wrong = expected == null ? null : files.FirstOrDefault(f => f.Crc != expected[f.Index]);
      if (wrong != null)
      {
        throw new InvalidDataException("The CRC of an entry does not match: " + wrong.Path);
      }
      crcs = files.ToDictionary(e => e.Path, e => e.Crc, StringComparer.OrdinalIgnoreCase);

      var zip = Path.Combine(root, CloudSaveFolder.ZipName);
      var freshZip = Path.Combine(fresh, CloudSaveFolder.ZipName);
      // The old folder, with the only other copy of the zip, is deleted right after the swap.
      WriteToDisk(freshZip, bytes);
      File.SetLastWriteTimeUtc(freshZip, File.GetLastWriteTimeUtc(zip));
      WriteToDisk(Path.Combine(work, OriginName), Encoding.UTF8.GetBytes(root));

      Directory.Move(root, old);
      try
      {
        Directory.Move(fresh, root);
      }
      catch
      {
        Directory.Move(old, root);
        throw;
      }
      Retire(work);

      return new CloudLoadResult { Kind = CloudLoadKind.Extracted, Written = files.Count };
    }
    catch
    {
      // old is the only copy of the folder when it could not be moved back.
      if (!Directory.Exists(old))
      {
        TryDelete(work);
      }
      throw;
    }
  }

  private static void WriteToDisk(string path, byte[] bytes)
  {
    using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
    stream.Write(bytes, 0, bytes.Length);
    stream.Flush(flushToDisk: true);
  }

  private static bool ContainsLink(DirectoryInfo directory) =>
    IsLink(directory)
    || directory.GetFileSystemInfos().Any(i => IsLink(i) || (i is DirectoryInfo child && ContainsLink(child)));

  private static bool IsLink(FileSystemInfo info) => (info.Attributes & FileAttributes.ReparsePoint) != 0;

  // Only the errors of reading the data count: a failure of another kind says nothing about the zip.
  private static bool IsBroken(byte[] bytes)
  {
    try
    {
      using var zip = new ZipArchive(new MemoryStream(bytes, writable: false));
      var crcs = ReadCrcs(bytes);
      // The original method deletes the folder before it fails on an entry rejected here.
      ReadEntries(bytes);
      for (var i = 0; i < zip.Entries.Count; i++)
      {
        var content = new MemoryStream();
        using (var source = zip.Entries[i].Open())
        {
          source.CopyTo(content);
        }
        if (content.Length != zip.Entries[i].Length
          || (crcs != null && Crc32.Compute(content.ToArray()) != crcs[i]))
        {
          return true;
        }
      }
      return false;
    }
    // The Mono runtime of the game reports damaged deflate data with an IOException, and .NET
    // Framework reports some damaged entry names with an ArgumentException.
    catch (Exception e) when (e is InvalidDataException || e is IOException || e is ArgumentException)
    {
      return true;
    }
  }

  // ZipArchiveEntry neither checks nor exposes the CRC. Returns null for a layout not read here (zip64).
  // https://pkware.cachefly.net/webdocs/casestudies/APPNOTE.TXT
  private static List<uint> ReadCrcs(byte[] zip)
  {
    var end = zip.Length - 22;
    while (end >= 0 && BitConverter.ToInt32(zip, end) != 0x06054b50)
    {
      end--;
    }
    if (end < 0)
    {
      return null;
    }

    var count = BitConverter.ToUInt16(zip, end + 10);
    long offset = BitConverter.ToUInt32(zip, end + 16);
    var crcs = new List<uint>(count);
    for (var i = 0; i < count; i++)
    {
      if (offset + 46 > end || BitConverter.ToInt32(zip, (int)offset) != 0x02014b50)
      {
        return null;
      }
      var at = (int)offset;
      crcs.Add(BitConverter.ToUInt32(zip, at + 16));
      offset += 46 + BitConverter.ToUInt16(zip, at + 28) + BitConverter.ToUInt16(zip, at + 30)
        + BitConverter.ToUInt16(zip, at + 32);
    }
    return count == ushort.MaxValue ? null : crcs;
  }

  private static List<Entry> ReadEntries(byte[] bytes)
  {
    using var zip = new ZipArchive(new MemoryStream(bytes, writable: false));
    var entries = new List<Entry>();
    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var invalid = Path.GetInvalidFileNameChars();
    for (var i = 0; i < zip.Entries.Count; i++)
    {
      var source = zip.Entries[i];
      var name = source.FullName.Replace('\\', '/');
      var isDirectory = name.EndsWith("/");
      var path = isDirectory ? name.Substring(0, name.Length - 1) : name;
      var parts = path.Split('/');
      if (path.Contains(":")
        || parts.Any(part => part == "" || part == "." || part == ".." || part.IndexOfAny(invalid) >= 0))
      {
        throw new InvalidDataException("The zip has an entry name which cannot be extracted: " + source.FullName);
      }
      if (path.Equals(CloudSaveFolder.ZipName, StringComparison.OrdinalIgnoreCase))
      {
        continue;
      }
      if (!seen.Add(path))
      {
        throw new InvalidDataException("The zip has an entry twice: " + source.FullName);
      }
      entries.Add(new Entry
      {
        Index = i,
        Path = path,
        IsDirectory = isDirectory,
        Length = source.Length,
        Modified = source.LastWriteTime.DateTime,
      });
    }
    return entries;
  }

  private static void ExtractInParallel(byte[] bytes, List<Entry> files, string destination)
  {
    var next = -1;
    var threads = Environment.ProcessorCount;
    // ZipArchive is not thread safe, so each worker opens its own over the shared bytes.
    Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads }, _ =>
    {
      using var zip = new ZipArchive(new MemoryStream(bytes, writable: false));
      int i;
      while ((i = Interlocked.Increment(ref next)) < files.Count)
      {
        var file = files[i];
        // ZipFile.ExtractToDirectory takes the time of the entry as local time.
        file.Crc = ExtractTo(zip.Entries[file.Index], Resolve(destination, file.Path), file.Length,
          DateTime.SpecifyKind(file.Modified, DateTimeKind.Local).ToUniversalTime());
      }
    });
  }

  private static uint ExtractTo(ZipArchiveEntry entry, string path, long length, DateTime modified)
  {
    var content = new MemoryStream();
    using (var source = entry.Open())
    {
      source.CopyTo(content);
    }
    if (content.Length != length)
    {
      throw new InvalidDataException($"Extracted {content.Length} bytes instead of {length}: {entry.FullName}");
    }
    var bytes = content.ToArray();
    File.WriteAllBytes(path, bytes);
    File.SetLastWriteTimeUtc(path, modified);
    return Crc32.Compute(bytes);
  }

  private static string Resolve(string root, string relative)
  {
    var path = Path.GetFullPath(Path.Combine(root, relative));
    if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
    {
      throw new InvalidDataException("A path outside the folder: " + relative);
    }
    return path;
  }

  private static void CleanUp(string workRoot, string folder, string zipSha256)
  {
    try
    {
      if (!Directory.Exists(workRoot))
      {
        return;
      }
      foreach (var work in Directory.GetDirectories(workRoot))
      {
        var old = Path.Combine(work, OldName);
        var origin = Path.Combine(work, OriginName);
        // old of an interrupted load may be the only copy of its world unless it holds the zip just loaded.
        if (!Directory.Exists(old)
          || !File.Exists(origin)
          || (File.ReadAllText(origin).Equals(folder, StringComparison.OrdinalIgnoreCase) && HasZip(old, zipSha256)))
        {
          TryDelete(work);
        }
      }
    }
    // The load has already succeeded, and the next one tries again.
    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
    {
    }
  }

  private static bool HasZip(string folder, string sha256)
  {
    var zip = Path.Combine(folder, CloudSaveFolder.ZipName);
    return File.Exists(zip) && CloudSaveRecord.Sha256(File.ReadAllBytes(zip)) == sha256;
  }

  private static void TryDelete(string directory)
  {
    try
    {
      if (Directory.Exists(directory))
      {
        // Deleting thousands of files one by one takes a large part of a load.
        Parallel.ForEach(Directory.GetFiles(directory, "*", SearchOption.AllDirectories), File.Delete);
        Directory.Delete(directory, recursive: true);
      }
    }
    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is AggregateException)
    {
    }
  }
}
