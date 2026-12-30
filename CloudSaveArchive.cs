using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MiscMods;

internal class CloudSaveResult
{
  internal bool KeptZip;
  internal int FileCount;
  internal Exception RecordError;
}

internal static class CloudSaveArchive
{
  private class Entry
  {
    internal string Name;
    internal DateTime Modified;
    internal long Length;
    internal uint Crc;
    internal byte[] Data = Array.Empty<byte>();
    internal bool Deflated;
  }

  // Such a folder comes from a two-file backup or from Steam Cloud. The original PrepareSteamCloud
  // deletes its cloud.zip before zipping the rest, so it must not run on the folder.
  internal static bool ZipIsTheOnlyCopy(string folder) =>
    !File.Exists(Path.Combine(folder, "game.txt")) && File.Exists(Path.Combine(folder, CloudSaveFolder.ZipName));

  // Replaces folder/cloud.zip with a zip of the folder. The old zip stays in place when this throws.
  internal static CloudSaveResult Save(string folder, string tmpZip, CloudSaveRecordStore records)
  {
    if (ZipIsTheOnlyCopy(folder))
    {
      return new CloudSaveResult { KeptZip = true };
    }

    records.Delete(folder);

    var root = CloudSaveFolder.Normalize(folder);
    var zip = Path.Combine(root, CloudSaveFolder.ZipName);

    var scan = CloudSaveFolder.Scan(root);
    var count = scan.Files.Count + scan.EmptyDirectories.Count;
    if (count >= ushort.MaxValue || scan.Files.Sum(f => f.Size) >= uint.MaxValue)
    {
      throw new NotSupportedException("The save folder needs zip64");
    }

    var entries = Pack(root, scan.Files);
    entries.AddRange(scan.EmptyDirectories.Select(d => new Entry { Name = d + "/", Modified = DateTime.Now }));
    Write(tmpZip, entries);
    Verify(tmpZip, entries);

    if (File.Exists(zip))
    {
      File.Replace(tmpZip, zip, null);
    }
    else
    {
      File.Move(tmpZip, zip);
    }

    var result = new CloudSaveResult { FileCount = scan.Files.Count };
    try
    {
      var info = new FileInfo(zip);
      records.Save(folder, new CloudSaveRecord
      {
        ZipSize = info.Length,
        ZipTime = info.LastWriteTimeUtc.Ticks,
        ZipSha256 = CloudSaveRecord.Sha256(File.ReadAllBytes(zip)),
        Files = scan.Files,
        Directories = scan.Directories,
      });
    }
    catch (Exception e)
    {
      result.RecordError = e;
    }
    return result;
  }

  // Returns false without writing anything when cloud.zip is not known to hold the last save.
  internal static bool TryCopyBackup(string folder, string target, CloudSaveRecordStore records)
  {
    var record = records.Load(folder);
    var zip = new FileInfo(Path.Combine(folder, CloudSaveFolder.ZipName));
    var index = Path.Combine(folder, "index.txt");
    if (record == null
      || !zip.Exists
      || zip.Length != record.ZipSize
      || zip.LastWriteTimeUtc.Ticks != record.ZipTime
      || !File.Exists(index)
      || CloudSaveRecord.Sha256(File.ReadAllBytes(zip.FullName)) != record.ZipSha256)
    {
      return false;
    }

    Directory.CreateDirectory(target);
    zip.CopyTo(Path.Combine(target, CloudSaveFolder.ZipName), overwrite: true);
    // The game lists a backup only when it has index.txt, so it is copied last.
    File.Copy(index, Path.Combine(target, "index.txt"), overwrite: true);
    return true;
  }

  private static List<Entry> Pack(string root, List<CloudSaveFile> files)
  {
    var entries = new Entry[files.Count];
    var largestFirst = Enumerable.Range(0, files.Count).OrderByDescending(i => files[i].Size);
    Parallel.ForEach(
      Partitioner.Create(largestFirst, EnumerablePartitionerOptions.NoBuffering),
      i => entries[i] = Pack(root, files[i]));
    return entries.ToList();
  }

  private static Entry Pack(string root, CloudSaveFile file)
  {
    var raw = File.ReadAllBytes(Path.Combine(root, file.Path));
    var entry = new Entry
    {
      Name = file.Path,
      Modified = new DateTime(file.Time, DateTimeKind.Utc).ToLocalTime(),
      Length = raw.Length,
      Crc = Crc32.Compute(raw),
    };
    if (raw.Length == 0)
    {
      return entry;
    }

    var compressed = new MemoryStream();
    // The Mono runtime of the game ignores the compression level.
    using (var deflate = new DeflateStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
    {
      deflate.Write(raw, 0, raw.Length);
    }
    entry.Data = compressed.ToArray();
    entry.Deflated = true;
    VerifyRoundTrip(file.Path, raw, entry.Data);
    return entry;
  }

  private static void VerifyRoundTrip(string name, byte[] raw, byte[] compressed)
  {
    using var inflate = new DeflateStream(new MemoryStream(compressed), CompressionMode.Decompress);
    var buffer = new byte[65536];
    var offset = 0;
    int read;
    while ((read = inflate.Read(buffer, 0, buffer.Length)) > 0)
    {
      for (var i = 0; i < read; i++)
      {
        if (offset + i >= raw.Length || buffer[i] != raw[offset + i])
        {
          throw new InvalidDataException("Compression changed the content of " + name);
        }
      }
      offset += read;
    }
    if (offset != raw.Length)
    {
      throw new InvalidDataException("Compression truncated " + name);
    }
  }

  // ZipArchive cannot take data which is already compressed, hence the format is written by hand.
  // https://pkware.cachefly.net/webdocs/casestudies/APPNOTE.TXT
  private static void Write(string path, List<Entry> entries)
  {
    using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
    using var writer = new BinaryWriter(stream);
    var offsets = new List<long>(entries.Count);
    foreach (var entry in entries)
    {
      offsets.Add(stream.Position);
      var name = Encoding.UTF8.GetBytes(entry.Name);
      writer.Write(0x04034b50);
      WriteCommonHeader(writer, entry, name);
      writer.Write(name);
      writer.Write(entry.Data);
    }

    var directoryStart = stream.Position;
    for (var i = 0; i < entries.Count; i++)
    {
      var name = Encoding.UTF8.GetBytes(entries[i].Name);
      writer.Write(0x02014b50);
      writer.Write((ushort)20); // version made by
      WriteCommonHeader(writer, entries[i], name);
      writer.Write((ushort)0); // comment length
      writer.Write((ushort)0); // disk number
      writer.Write((ushort)0); // internal attributes
      writer.Write(0); // external attributes
      writer.Write(checked((uint)offsets[i]));
      writer.Write(name);
    }
    var directoryEnd = stream.Position;

    writer.Write(0x06054b50);
    writer.Write(0); // disk numbers
    writer.Write((ushort)entries.Count);
    writer.Write((ushort)entries.Count);
    writer.Write(checked((uint)(directoryEnd - directoryStart)));
    writer.Write(checked((uint)directoryStart));
    writer.Write((ushort)0); // comment length
    writer.Flush();
    stream.Flush(flushToDisk: true);
  }

  private static void WriteCommonHeader(BinaryWriter writer, Entry entry, byte[] name)
  {
    var time = entry.Modified.Year < 1980 || entry.Modified.Year > 2107 ? new DateTime(1980, 1, 1) : entry.Modified;
    writer.Write((ushort)20); // version needed
    writer.Write((ushort)0x800); // UTF-8 names
    writer.Write((ushort)(entry.Deflated ? 8 : 0));
    writer.Write((ushort)(time.Hour << 11 | time.Minute << 5 | time.Second / 2));
    writer.Write((ushort)((time.Year - 1980) << 9 | time.Month << 5 | time.Day));
    writer.Write(entry.Crc);
    writer.Write((uint)entry.Data.Length);
    writer.Write(checked((uint)entry.Length));
    writer.Write((ushort)name.Length);
    writer.Write((ushort)0); // extra field length
  }

  private static void Verify(string path, List<Entry> entries)
  {
    using var zip = ZipFile.OpenRead(path);
    if (zip.Entries.Count != entries.Count)
    {
      throw new InvalidDataException($"The zip has {zip.Entries.Count} entries instead of {entries.Count}");
    }
    for (var i = 0; i < entries.Count; i++)
    {
      var written = zip.Entries[i];
      if (written.FullName != entries[i].Name
        || written.Length != entries[i].Length
        || written.CompressedLength != entries[i].Data.Length)
      {
        throw new InvalidDataException("The zip entry does not match: " + entries[i].Name);
      }
    }
  }

  private static class Crc32
  {
    private static readonly uint[][] Tables = CreateTables();

    private static uint[][] CreateTables()
    {
      var tables = new uint[8][];
      for (var k = 0; k < 8; k++)
      {
        tables[k] = new uint[256];
      }
      for (uint i = 0; i < 256; i++)
      {
        var c = i;
        for (var bit = 0; bit < 8; bit++)
        {
          c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }
        tables[0][i] = c;
      }
      for (var i = 0; i < 256; i++)
      {
        for (var k = 1; k < 8; k++)
        {
          tables[k][i] = (tables[k - 1][i] >> 8) ^ tables[0][tables[k - 1][i] & 255];
        }
      }
      return tables;
    }

    // Slicing-by-8: the byte-at-a-time loop is several times slower on large saves.
    internal static uint Compute(byte[] bytes)
    {
      var t = Tables;
      var crc = ~0u;
      var i = 0;
      for (; i + 8 <= bytes.Length; i += 8)
      {
        crc ^= (uint)(bytes[i] | bytes[i + 1] << 8 | bytes[i + 2] << 16 | bytes[i + 3] << 24);
        crc = t[7][crc & 255] ^ t[6][(crc >> 8) & 255] ^ t[5][(crc >> 16) & 255] ^ t[4][crc >> 24]
          ^ t[3][bytes[i + 4]] ^ t[2][bytes[i + 5]] ^ t[1][bytes[i + 6]] ^ t[0][bytes[i + 7]];
      }
      for (; i < bytes.Length; i++)
      {
        crc = t[0][(crc ^ bytes[i]) & 255] ^ (crc >> 8);
      }
      return ~crc;
    }
  }
}
