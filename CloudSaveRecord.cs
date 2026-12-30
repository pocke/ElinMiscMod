using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace MiscMods;

// What the save folder and its cloud.zip looked like when the two had the same content.
internal class CloudSaveRecord
{
  internal const int CurrentVersion = 2;

  public int Version = CurrentVersion;
  public long ZipSize;
  public long ZipTime;
  public string ZipSha256;
  public List<CloudSaveFile> Files;
  public List<string> Directories;

  internal static string Sha256(byte[] bytes)
  {
    using var sha = SHA256.Create();
    return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
  }
}

internal class CloudSaveFile
{
  public string Path;
  public long Size;
  public long Time;
  public uint Crc;
}

internal class CloudSaveRecordStore
{
  private readonly string directory;

  internal CloudSaveRecordStore(string directory)
  {
    this.directory = directory;
  }

  private string PathFor(string folder)
  {
    var key = Encoding.UTF8.GetBytes(CloudSaveFolder.Normalize(folder).ToUpperInvariant());
    return Path.Combine(directory, CloudSaveRecord.Sha256(key) + ".json");
  }

  // Returns null when there is no record which can be trusted.
  internal CloudSaveRecord Load(string folder)
  {
    CloudSaveRecord record;
    try
    {
      var path = PathFor(folder);
      if (!File.Exists(path))
      {
        return null;
      }
      record = JsonConvert.DeserializeObject<CloudSaveRecord>(File.ReadAllText(path));
    }
    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is JsonException)
    {
      return null;
    }

    if (record?.Version != CloudSaveRecord.CurrentVersion
      || record.ZipSha256 == null
      || record.Files == null
      || record.Directories == null)
    {
      return null;
    }
    return record;
  }

  internal void Save(string folder, CloudSaveRecord record)
  {
    Directory.CreateDirectory(directory);
    var path = PathFor(folder);
    var tmp = path + ".tmp";
    File.WriteAllText(tmp, JsonConvert.SerializeObject(record));
    if (File.Exists(path))
    {
      File.Replace(tmp, path, null);
    }
    else
    {
      File.Move(tmp, path);
    }
  }

  internal void Delete(string folder)
  {
    var path = PathFor(folder);
    // File.Delete throws when the parent directory is missing.
    if (File.Exists(path))
    {
      File.Delete(path);
    }
  }
}
