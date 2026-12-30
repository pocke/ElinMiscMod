using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Linq;
using Xunit;

namespace MiscMods.Tests;

public class CloudLoadArchiveTests : IDisposable
{
  private readonly TempSave save = new();

  public void Dispose() => save.Dispose();

  private CloudLoadResult Load() => CloudLoadArchive.Load(save.Folder, save.Work, save.Records);

  private bool WorkIsEmpty() => !Directory.Exists(save.Work) || Directory.GetFileSystemEntries(save.Work).Length == 0;

  private Dictionary<string, DateTime> WriteTimes() =>
    Directory.GetFiles(save.Folder, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.GetLastWriteTimeUtc);

  private void ReplaceZip(Action<ZipArchive> fill)
  {
    File.Delete(save.Zip);
    using var zip = ZipFile.Open(save.Zip, ZipArchiveMode.Create);
    fill(zip);
  }

  private static void Add(ZipArchive zip, string name, string content)
  {
    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
    writer.Write(content);
  }

  [Fact]
  public void WritesNothingWhenTheFolderMatchesTheZip()
  {
    save.Populate();
    save.Save();
    var times = WriteTimes();

    var result = Load();

    Assert.Equal(CloudLoadKind.Unchanged, result.Kind);
    Assert.Equal(times, WriteTimes());
    Assert.False(Directory.Exists(save.Work));
  }

  [Fact]
  public void BringsTheFolderBackToTheZip()
  {
    save.Populate();
    var want = TempSave.Snapshot(save.Folder);
    save.Save();
    save.Write("game.txt", "a longer or shorter content");
    File.WriteAllText(save.PathOf("1/map"), "MAP OF ZONE 1");
    File.SetLastWriteTimeUtc(save.PathOf("1/map"), DateTime.UtcNow.AddMinutes(1));
    File.Delete(save.PathOf("index.txt"));
    save.Write("extra", "not in the zip");
    save.Write("4/map", "a map made after the save");
    Directory.Delete(save.PathOf("3"), recursive: true);
    Directory.Delete(save.PathOf("日本語のフォルダ"), recursive: true);
    save.Write("日本語のフォルダ", "a file where the zip has a directory");

    var result = Load();

    Assert.Equal(CloudLoadKind.Patched, result.Kind);
    Assert.Equal(want, TempSave.Snapshot(save.Folder));
    Assert.True(WorkIsEmpty());
    Assert.Equal(CloudLoadKind.Unchanged, Load().Kind);
  }

  [Fact]
  public void ExtractsAZipWhichDiffersFromTheRecord()
  {
    save.Populate();
    save.Save();
    ReplaceZip(zip =>
    {
      Add(zip, "game.txt", "saved on another PC");
      Add(zip, "5/map", "a new map");
      zip.CreateEntry("6/");
    });
    var want = TempSave.ExtractAndSnapshot(save.Zip, Path.Combine(save.Root, "want"));
    var zipBytes = File.ReadAllBytes(save.Zip);

    var result = Load();

    Assert.Equal(CloudLoadKind.Extracted, result.Kind);
    Assert.Equal(want, TempSave.Snapshot(save.Folder));
    Assert.Equal(zipBytes, File.ReadAllBytes(save.Zip));
    Assert.True(WorkIsEmpty());
    Assert.Equal(CloudLoadKind.Unchanged, Load().Kind);
  }

  [Fact]
  public void ExtractsEveryFileOfATwoFileBackup()
  {
    save.Populate();
    var want = TempSave.Snapshot(save.Folder);
    save.Save();
    foreach (var path in Directory.GetDirectories(save.Folder))
    {
      Directory.Delete(path, recursive: true);
    }
    File.Delete(save.PathOf("game.txt"));
    var vanilla = Path.Combine(save.Root, "vanilla");
    ZipFile.ExtractToDirectory(save.Zip, vanilla);
    File.Delete(Directory.GetFiles(Path.Combine(save.Root, "CloudSaveRecords")).Single());

    var result = Load();

    Assert.Equal(CloudLoadKind.Extracted, result.Kind);
    Assert.Equal(want, TempSave.Snapshot(save.Folder));
    Assert.Equal(
      File.GetLastWriteTimeUtc(Path.Combine(vanilla, "game.txt")),
      File.GetLastWriteTimeUtc(save.PathOf("game.txt")));
  }

  [Fact]
  public void KeepsTheFolderWhenItCannotBeMovedAway()
  {
    save.Populate();
    save.Save();
    File.Delete(Directory.GetFiles(Path.Combine(save.Root, "CloudSaveRecords")).Single());
    var want = TempSave.Snapshot(save.Folder);

    using (new FileStream(save.PathOf("1/map"), FileMode.Open, FileAccess.Read, FileShare.Read))
    {
      Assert.ThrowsAny<IOException>(() => Load());
    }

    Assert.Equal(want, TempSave.Snapshot(save.Folder));
    Assert.True(File.Exists(save.Zip));
    Assert.True(WorkIsEmpty());
  }

  // The state left when the game dies between moving the old folder away and moving the new one in.
  private void LeaveAnInterruptedSwap(string name)
  {
    var work = Path.Combine(save.Work, name);
    Directory.CreateDirectory(Path.Combine(work, "new"));
    File.WriteAllText(Path.Combine(work, "origin.txt"), save.Folder);
    Directory.Move(save.Folder, Path.Combine(work, "old"));
  }

  [Fact]
  public void RestoresTheFolderOfAnInterruptedLoad()
  {
    save.Populate();
    save.Save();
    var want = TempSave.Snapshot(save.Folder);
    LeaveAnInterruptedSwap("interrupted");

    var restored = CloudLoadArchive.Recover(save.Work);

    Assert.Equal(new[] { save.Folder }, restored);
    Assert.Equal(want, TempSave.Snapshot(save.Folder));
    Assert.True(File.Exists(save.Zip));
    Assert.True(WorkIsEmpty());
  }

  [Fact]
  public void ExtractsEverythingWhenPatchingTheFolderFails()
  {
    save.Populate();
    var want = TempSave.Snapshot(save.Folder);
    save.Save();
    var record = save.Records.Load(save.Folder);
    record.Files.Add(new CloudSaveFile { Path = "not in the zip" });
    save.Records.Save(save.Folder, record);

    var result = Load();

    Assert.Equal(CloudLoadKind.Extracted, result.Kind);
    Assert.NotNull(result.PatchError);
    Assert.Equal(want, TempSave.Snapshot(save.Folder));
    Assert.True(WorkIsEmpty());
  }

  // Application.persistentDataPath, on which the game builds its paths, is separated by '/'.
  [Fact]
  public void ExtractsUnderAWorkRootSpelledWithSlashes()
  {
    save.Populate();
    var want = TempSave.Snapshot(save.Folder);
    save.Save();
    File.Delete(Directory.GetFiles(Path.Combine(save.Root, "CloudSaveRecords")).Single());

    var result = CloudLoadArchive.Load(
      save.Folder.Replace('\\', '/'), save.Work.Replace('\\', '/'), save.Records);

    Assert.Equal(CloudLoadKind.Extracted, result.Kind);
    Assert.Equal(want, TempSave.Snapshot(save.Folder));
    Assert.True(WorkIsEmpty());
  }

  private string Old => Path.Combine(save.Work, "interrupted", "old");

  [Fact]
  public void KeepsAMovedFolderWhenTheFolderInItsPlaceHasAnotherZip()
  {
    save.Populate();
    save.Save();
    LeaveAnInterruptedSwap("interrupted");
    Directory.CreateDirectory(save.Folder);
    save.Write("game.txt", "another world under the same name");
    save.Save();

    Assert.Empty(CloudLoadArchive.Recover(save.Work));
    Load();

    Assert.True(Directory.Exists(Old));
  }

  [Fact]
  public void RemovesAMovedFolderOnceTheSameZipHasBeenLoaded()
  {
    save.Populate();
    save.Save();
    var zip = File.ReadAllBytes(save.Zip);
    LeaveAnInterruptedSwap("interrupted");
    Directory.CreateDirectory(save.Folder);
    File.WriteAllBytes(save.Zip, zip);

    Load();

    Assert.True(WorkIsEmpty());
  }

  [Fact]
  public void RemovesAMovedFolderWhichHasNoOriginLeft()
  {
    save.Populate();
    save.Save();
    Directory.CreateDirectory(Old);

    Load();

    Assert.True(WorkIsEmpty());
  }

  // A handle in the replaced folder keeps it from being removed, and the world may be deleted before the next load.
  [Fact]
  public void DoesNotRestoreAReplacedFolderWhichCouldNotBeRemoved()
  {
    var work = Path.Combine(save.Work, "interrupted");
    Directory.CreateDirectory(Old);
    File.WriteAllText(Path.Combine(work, "origin.txt"), Path.Combine(save.Root, "Cloud Save", "deleted world"));
    File.WriteAllText(Path.Combine(Old, "game.txt"), "{}");

    using (new FileStream(Path.Combine(Old, "game.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
    {
      CloudLoadArchive.Retire(work);
    }

    Assert.Empty(CloudLoadArchive.Recover(save.Work));
  }

  [Fact]
  public void KeepsTheMovedFolderOfAnotherWorld()
  {
    save.Populate();
    save.Save();
    Directory.CreateDirectory(Old);
    File.WriteAllText(Path.Combine(save.Work, "interrupted", "origin.txt"), Path.Combine(save.Root, "Cloud Save", "world_2"));

    Load();

    Assert.True(Directory.Exists(Old));
  }

  [Fact]
  public void RestoresTheOtherFoldersWhenOneCannotBeRestored()
  {
    save.Populate();
    LeaveAnInterruptedSwap("interrupted");
    foreach (var name in new[] { "unrestorable", "empty" })
    {
      var broken = Path.Combine(save.Work, name);
      Directory.CreateDirectory(Path.Combine(broken, "old"));
      File.WriteAllText(
        Path.Combine(broken, "origin.txt"),
        name == "empty" ? "" : Path.Combine(save.Root, "no such parent", "world"));
      Directory.SetCreationTimeUtc(broken, DateTime.UtcNow.AddMinutes(1));
    }

    var restored = CloudLoadArchive.Recover(save.Work);

    Assert.Equal(new[] { save.Folder }, restored);
  }

  [Fact]
  public void RewritesAFileWhoseContentChangedWithoutChangingItsSizeAndTime()
  {
    save.Populate();
    var want = TempSave.Snapshot(save.Folder);
    save.Save();
    var time = File.GetLastWriteTimeUtc(save.PathOf("game.txt"));
    File.WriteAllBytes(save.PathOf("game.txt"), new byte[new FileInfo(save.PathOf("game.txt")).Length]);
    File.SetLastWriteTimeUtc(save.PathOf("game.txt"), time);

    var result = Load();

    Assert.Equal(CloudLoadKind.Patched, result.Kind);
    Assert.Equal(want, TempSave.Snapshot(save.Folder));
  }

  // The same check has to work on the record which a full extraction writes.
  [Fact]
  public void RewritesADamagedFileAfterAFullExtraction()
  {
    save.Populate();
    var want = TempSave.Snapshot(save.Folder);
    save.Save();
    File.Delete(Directory.GetFiles(Path.Combine(save.Root, "CloudSaveRecords")).Single());
    Load();
    var time = File.GetLastWriteTimeUtc(save.PathOf("1/map"));
    File.WriteAllText(save.PathOf("1/map"), "MAP OF ZONE 1");
    File.SetLastWriteTimeUtc(save.PathOf("1/map"), time);

    Load();

    Assert.Equal(want, TempSave.Snapshot(save.Folder));
  }

  // The original extraction rounds the times to the 2 seconds of the zip format.
  [Fact]
  public void OnlyResetsTheTimeOfAFileWhoseContentIsUnchanged()
  {
    save.Populate();
    save.Save();
    var times = WriteTimes();
    File.SetLastWriteTimeUtc(save.PathOf("game.txt"), DateTime.UtcNow.AddMinutes(1));

    var result = Load();

    Assert.Equal(0, result.Written);
    Assert.Equal(times, WriteTimes());
  }

  [Fact]
  public void ExtractsEverythingWhenMostFilesDiffer()
  {
    for (var i = 0; i < 1100; i++)
    {
      save.Write($"1/{i}", $"file {i}");
    }
    save.Write("game.txt", "{}");
    var want = TempSave.Snapshot(save.Folder);
    save.Save();
    Directory.Delete(save.PathOf("1"), recursive: true);

    var result = Load();

    Assert.Equal(CloudLoadKind.Extracted, result.Kind);
    Assert.Null(result.PatchError);
    Assert.Equal(want, TempSave.Snapshot(save.Folder));
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public void LeavesAFolderWithALinkToTheOriginalMethod(bool folderItself)
  {
    save.Populate();
    save.Save();
    var link = folderItself ? save.Folder : save.PathOf("1/link");
    var target = Path.Combine(save.Root, "target of the link");
    if (folderItself)
    {
      Directory.Move(save.Folder, target);
    }
    else
    {
      Directory.CreateDirectory(target);
    }
    File.WriteAllText(Path.Combine(target, "precious"), "not part of the zip");
    using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
    {
      UseShellExecute = false,
      CreateNoWindow = true,
    }))
    {
      mklink.WaitForExit();
      Assert.Equal(0, mklink.ExitCode);
    }

    try
    {
      Assert.Throws<NotSupportedException>(() => Load());
      Assert.True(File.Exists(Path.Combine(target, "precious")));
    }
    finally
    {
      // Deleting the temporary folder must not go through the link.
      if (Directory.Exists(link))
      {
        Directory.Delete(link);
      }
    }
  }

  private void AssertKeptFolder()
  {
    var want = TempSave.Snapshot(save.Folder);
    var zip = File.ReadAllBytes(save.Zip);

    var result = Load();

    Assert.Equal(CloudLoadKind.BrokenZip, result.Kind);
    Assert.Equal(want, TempSave.Snapshot(save.Folder));
    Assert.Equal(zip, File.ReadAllBytes(save.Zip));
    Assert.Null(save.Records.Load(save.Folder));
    Assert.True(WorkIsEmpty());
  }

  // Makes the deflate stream of the first entry start with the reserved block type.
  private void DamageTheCompressedData()
  {
    var bytes = File.ReadAllBytes(save.Zip);
    bytes[30 + BitConverter.ToUInt16(bytes, 26) + BitConverter.ToUInt16(bytes, 28)] = 0x07;
    File.WriteAllBytes(save.Zip, bytes);
  }

  [Fact]
  public void KeepsTheFolderWhenTheZipCannotBeOpened()
  {
    save.Populate();
    save.Save();
    File.WriteAllText(save.Zip, "not a zip");

    AssertKeptFolder();
  }

  [Fact]
  public void KeepsTheFolderWhenTheCompressedDataOfTheZipIsDamaged()
  {
    save.Populate();
    save.Save();
    DamageTheCompressedData();

    AssertKeptFolder();
  }

  [Fact]
  public void FailsForABrokenZipWhenTheFolderHasNoGameTxt()
  {
    save.Populate();
    save.Save();
    DamageTheCompressedData();
    File.Delete(save.PathOf("game.txt"));
    var zip = File.ReadAllBytes(save.Zip);

    Assert.ThrowsAny<Exception>(() => Load());

    Assert.Equal(zip, File.ReadAllBytes(save.Zip));
  }

  // The data inflates without an error, so only the CRC tells that the zip is broken.
  [Fact]
  public void KeepsTheFolderWhenACrcOfTheZipIsWrong()
  {
    save.Populate();
    save.Save();
    var bytes = File.ReadAllBytes(save.Zip);
    var directory = BitConverter.ToInt32(bytes, bytes.Length - 6);
    bytes[directory + 16] ^= 0xFF;
    File.WriteAllBytes(save.Zip, bytes);

    AssertKeptFolder();
  }

  // The original method deletes the folder before it fails on such an entry.
  [Theory]
  [InlineData("../outside")]
  [InlineData("a/../../outside")]
  [InlineData("..\\outside")]
  [InlineData("/outside")]
  [InlineData("C:/outside")]
  public void KeepsTheFolderWhenTheZipHasAnEntryOutsideIt(string name)
  {
    save.Populate();
    ReplaceZip(zip => Add(zip, name, "evil"));

    AssertKeptFolder();

    Assert.Empty(Directory.GetFiles(save.Root, "outside", SearchOption.AllDirectories));
  }

  [Fact]
  public void KeepsTheFolderWhenTheZipHasAnEntryTwice()
  {
    save.Populate();
    ReplaceZip(zip =>
    {
      Add(zip, "game.txt", "one");
      Add(zip, "game.txt", "two");
    });

    AssertKeptFolder();
  }

  [Fact]
  public void ReportsAMovedFolderWhichIsNotPutBack()
  {
    save.Populate();
    LeaveAnInterruptedSwap("interrupted");
    Directory.CreateDirectory(save.Folder);
    var errors = new List<Exception>();

    CloudLoadArchive.Recover(save.Work, errors.Add);

    Assert.Contains(Old, Assert.Single(errors).Message);
  }

  // ZipArchive does not create such a name, so it is written over a placeholder.
  [Theory]
  [InlineData('<')]
  [InlineData('*')]
  [InlineData('\u0001')]
  public void KeepsTheFolderWhenTheZipHasAnEntryNameWindowsDoesNotAllow(char c)
  {
    save.Populate();
    ReplaceZip(zip => Add(zip, "badQname", "content"));
    var bytes = File.ReadAllBytes(save.Zip);
    for (var i = 0; i < bytes.Length - 8; i++)
    {
      if (Encoding.ASCII.GetString(bytes, i, 8) == "badQname")
      {
        bytes[i + 3] = (byte)c;
      }
    }
    File.WriteAllBytes(save.Zip, bytes);

    AssertKeptFolder();
  }

  [Fact]
  public void KeepsTheFolderWhenTheZipHasAFileAndADirectoryOfTheSameName()
  {
    save.Populate();
    ReplaceZip(zip =>
    {
      Add(zip, "entry", "content");
      zip.CreateEntry("entry/");
    });

    AssertKeptFolder();
  }
}
