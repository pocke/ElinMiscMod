using System;
using System.Collections.Generic;
using System.IO;

namespace MiscMods;

internal class CloudSaveFolder
{
  internal const string ZipName = "cloud.zip";

  // Paths are relative to the folder and separated by '/', as in the zip.
  internal List<CloudSaveFile> Files { get; } = new();
  internal List<string> Directories { get; } = new();
  internal List<string> EmptyDirectories { get; } = new();

  // The game joins paths as "Cloud Save/" + "/" + id, and records are looked up by the spelling.
  internal static string Normalize(string path) => Path.GetFullPath(path).TrimEnd('\\');

  // The zip at the root is left out, as it is the archive of everything else.
  internal static CloudSaveFolder Scan(string folder)
  {
    var root = new DirectoryInfo(Normalize(folder));
    var result = new CloudSaveFolder();
    result.Add(root, "");
    return result;
  }

  private void Add(DirectoryInfo directory, string prefix)
  {
    foreach (var info in directory.GetFileSystemInfos())
    {
      var path = prefix + info.Name;
      if (info is DirectoryInfo child)
      {
        Directories.Add(path);
        var before = Files.Count + Directories.Count;
        Add(child, path + "/");
        if (Files.Count + Directories.Count == before)
        {
          EmptyDirectories.Add(path);
        }
      }
      else if (!path.Equals(ZipName, StringComparison.OrdinalIgnoreCase))
      {
        var file = (FileInfo)info;
        Files.Add(new CloudSaveFile { Path = path, Size = file.Length, Time = file.LastWriteTimeUtc.Ticks });
      }
    }
  }
}
