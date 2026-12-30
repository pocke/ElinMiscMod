using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Xunit;

namespace MiscMods.Tests;

public class CloudSaveArchiveTests : IDisposable
{
  private readonly TempSave save = new();

  public void Dispose() => save.Dispose();

  [Fact]
  public void WritesTheSameEntriesAsCreateFromDirectory()
  {
    save.Populate();
    var expected = Path.Combine(save.Root, "expected.zip");
    ZipFile.CreateFromDirectory(save.Folder, expected);
    save.Write("cloud.zip", "the zip of the previous save");

    save.Save();

    using var want = ZipFile.OpenRead(expected);
    using var got = ZipFile.OpenRead(save.Zip);
    Assert.Equal(
      want.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal),
      got.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal));
    foreach (var entry in want.Entries)
    {
      var actual = got.GetEntry(entry.FullName);
      Assert.Equal(entry.Length, actual.Length);
      // CreateFromDirectory stamps directory entries with the current time.
      if (!entry.FullName.EndsWith("/"))
      {
        Assert.Equal(entry.LastWriteTime, actual.LastWriteTime);
      }
    }
    Assert.Equal(
      TempSave.ExtractAndSnapshot(expected, Path.Combine(save.Root, "want")),
      TempSave.ExtractAndSnapshot(save.Zip, Path.Combine(save.Root, "got")));
    Assert.False(File.Exists(save.TmpZip));
  }

  [Fact]
  public void KeepsTheOldZipWhenAFileCannotBeRead()
  {
    save.Populate();
    save.Save();
    var old = File.ReadAllBytes(save.Zip);

    using (new FileStream(save.PathOf("1/map"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
      Assert.ThrowsAny<Exception>(() => save.Save());
    }

    Assert.Equal(old, File.ReadAllBytes(save.Zip));
    Assert.Null(save.Records.Load(save.Folder));
  }

  // A folder restored from a two-file backup holds nothing but index.txt and cloud.zip.
  [Fact]
  public void KeepsTheZipOfAFolderWithoutGameTxt()
  {
    save.Write("index.txt", "{}");
    save.Write("cloud.zip", "the only copy of the save");

    save.Save();

    Assert.Equal("the only copy of the save", File.ReadAllText(save.Zip));
    Assert.Null(save.Records.Load(save.Folder));
  }

  [Fact]
  public void RecordsTheZipAndEveryFile()
  {
    save.Populate();

    save.Save();

    var record = save.Records.Load(save.Folder);
    Assert.Equal(new FileInfo(save.Zip).Length, record.ZipSize);
    Assert.Equal(File.GetLastWriteTimeUtc(save.Zip).Ticks, record.ZipTime);
    Assert.Equal(CloudSaveRecord.Sha256(File.ReadAllBytes(save.Zip)), record.ZipSha256);
    Assert.Equal(Crcs(save.Zip)["game.txt"], record.Files.Single(f => f.Path == "game.txt").Crc);
    Assert.Equal(
      new[] { "1/empty", "1/map", "2/cloud.zip", "game.txt", "index.txt", "日本語のフォルダ/ファイル.txt" },
      record.Files.Select(f => f.Path).OrderBy(n => n, StringComparer.Ordinal));
    Assert.Equal(
      new[] { "1", "2", "3", "3/inner", "Temp", "日本語のフォルダ" },
      record.Directories.OrderBy(n => n, StringComparer.Ordinal));
  }

  [Fact]
  public void FindsTheRecordThroughADifferentSpellingOfTheFolder()
  {
    save.Populate();
    save.Save();

    var spelled = save.Root + "/Cloud Save//world_1/";

    Assert.NotNull(save.Records.Load(spelled));
  }

  [Fact]
  public void CopiesTwoFilesAsABackupThatRestoresEveryFile()
  {
    save.Populate();
    var want = TempSave.Snapshot(save.Folder);
    save.Save();
    var backup = Path.Combine(save.Root, "Cloud Backup", "1");

    Assert.True(CloudSaveArchive.TryCopyBackup(save.Folder, backup, save.Records));

    Assert.Equal(
      new[] { "cloud.zip", "index.txt" },
      Directory.GetFileSystemEntries(backup).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
    Assert.Equal(want, TempSave.ExtractAndSnapshot(Path.Combine(backup, "cloud.zip"), Path.Combine(save.Root, "restored")));
  }

  [Fact]
  public void DoesNotCopyTwoFilesWhenTheZipDiffersFromTheRecord()
  {
    save.Populate();
    save.Save();
    File.SetLastWriteTimeUtc(save.Zip, File.GetLastWriteTimeUtc(save.Zip).AddMinutes(1));

    Assert.False(CloudSaveArchive.TryCopyBackup(save.Folder, Path.Combine(save.Root, "backup"), save.Records));
    Assert.False(Directory.Exists(Path.Combine(save.Root, "backup")));
  }

  [Theory]
  [InlineData(null)]
  [InlineData("{ broken")]
  [InlineData("{\"Version\":0}")]
  public void DoesNotCopyTwoFilesWithoutAUsableRecord(string content)
  {
    save.Populate();
    save.Save();
    foreach (var file in Directory.GetFiles(Path.Combine(save.Root, "CloudSaveRecords")))
    {
      if (content == null)
      {
        File.Delete(file);
      }
      else
      {
        File.WriteAllText(file, content);
      }
    }

    Assert.False(CloudSaveArchive.TryCopyBackup(save.Folder, Path.Combine(save.Root, "backup"), save.Records));
  }

  [Fact]
  public void KeepsTheZipOfAFolderWithoutGameTxtWhoseRecordIsLocked()
  {
    save.Populate();
    save.Save();
    File.Delete(save.PathOf("game.txt"));
    var zip = File.ReadAllBytes(save.Zip);
    var record = Directory.GetFiles(Path.Combine(save.Root, "CloudSaveRecords")).Single();

    using (new FileStream(record, FileMode.Open, FileAccess.Read, FileShare.Read))
    {
      save.Save();
    }

    Assert.Equal(zip, File.ReadAllBytes(save.Zip));
  }

  [Fact]
  public void DoesNotCopyTwoFilesWhenOnlyTheContentOfTheZipChanged()
  {
    save.Populate();
    save.Save();
    var time = File.GetLastWriteTimeUtc(save.Zip);
    File.WriteAllBytes(save.Zip, new byte[new FileInfo(save.Zip).Length]);
    File.SetLastWriteTimeUtc(save.Zip, time);

    Assert.False(CloudSaveArchive.TryCopyBackup(save.Folder, Path.Combine(save.Root, "backup"), save.Records));
  }

  [Fact]
  public void WritesTheSameCrcAsCreateFromDirectory()
  {
    save.Populate();
    var expected = Path.Combine(save.Root, "expected.zip");
    ZipFile.CreateFromDirectory(save.Folder, expected);

    save.Save();

    Assert.Equal(Crcs(expected), Crcs(save.Zip));
  }

  // ZipArchiveEntry of .NET Framework does not expose the CRC, so it is read from the central directory.
  private static SortedDictionary<string, uint> Crcs(string zip)
  {
    var bytes = File.ReadAllBytes(zip);
    var result = new SortedDictionary<string, uint>(StringComparer.Ordinal);
    var end = bytes.Length - 22;
    var offset = BitConverter.ToInt32(bytes, end + 16);
    while (offset < end)
    {
      var nameLength = BitConverter.ToUInt16(bytes, offset + 28);
      var name = Encoding.UTF8.GetString(bytes, offset + 46, nameLength);
      result[name] = BitConverter.ToUInt32(bytes, offset + 16);
      offset += 46 + nameLength + BitConverter.ToUInt16(bytes, offset + 30) + BitConverter.ToUInt16(bytes, offset + 32);
    }
    return result;
  }

  // The original method deletes cloud.zip before zipping, and Windows ignores the case of the name.
  [Fact]
  public void LeavesOutTheZipAtTheRootWhateverItsCase()
  {
    save.Populate();
    save.Write("Cloud.zip", "the zip of the previous save");

    save.Save();

    using var zip = ZipFile.OpenRead(save.Zip);
    Assert.DoesNotContain(zip.Entries, e => e.FullName.Equals("cloud.zip", StringComparison.OrdinalIgnoreCase));
  }
}
