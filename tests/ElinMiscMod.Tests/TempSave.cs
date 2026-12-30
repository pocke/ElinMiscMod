using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace MiscMods.Tests;

internal sealed class TempSave : IDisposable
{
  internal string Root { get; } = Path.Combine(Path.GetTempPath(), "ElinMiscModTests", Guid.NewGuid().ToString("N"));
  internal string Folder => Path.Combine(Root, "Cloud Save", "world_1");
  internal string TmpZip => Path.Combine(Root, "Cloud Save", "cloud.zip");
  internal string Work => Path.Combine(Root, "CloudLoad");
  internal string Zip => Path.Combine(Folder, "cloud.zip");
  internal CloudSaveRecordStore Records { get; }

  internal TempSave()
  {
    Records = new CloudSaveRecordStore(Path.Combine(Root, "CloudSaveRecords"));
    Directory.CreateDirectory(Folder);
  }

  internal void Populate()
  {
    Write("index.txt", "{\"id\":\"world_1\"}");
    Write("game.txt", string.Concat(Enumerable.Repeat("{\"name\":\"プレイヤー\"}\n", 5000)));
    Write("1/map", "map of zone 1");
    Write("1/empty", "");
    Write("2/cloud.zip", "a nested file which only shares the name");
    Write("日本語のフォルダ/ファイル.txt", "中身");
    Directory.CreateDirectory(PathOf("Temp"));
    Directory.CreateDirectory(PathOf("3/inner"));
  }

  internal string PathOf(string relative) => Path.Combine(Folder, relative.Replace('/', Path.DirectorySeparatorChar));

  internal void Write(string relative, string text)
  {
    Directory.CreateDirectory(Path.GetDirectoryName(PathOf(relative)));
    File.WriteAllText(PathOf(relative), text);
  }

  internal void Save() => CloudSaveArchive.Save(Folder, TmpZip, Records);

  // Files map to their bytes in base64 and directories, with a trailing slash, to "".
  internal static SortedDictionary<string, string> Snapshot(string folder)
  {
    var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
    foreach (var path in Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories))
    {
      var relative = path.Substring(folder.Length + 1).Replace('\\', '/');
      if (relative == "cloud.zip")
      {
        continue;
      }
      if (Directory.Exists(path))
      {
        result[relative + "/"] = "";
      }
      else
      {
        result[relative] = Convert.ToBase64String(File.ReadAllBytes(path));
      }
    }
    return result;
  }

  internal static SortedDictionary<string, string> ExtractAndSnapshot(string zip, string destination)
  {
    ZipFile.ExtractToDirectory(zip, destination);
    return Snapshot(destination);
  }

  public void Dispose() => Directory.Delete(Root, recursive: true);
}
