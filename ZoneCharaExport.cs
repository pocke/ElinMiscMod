using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Ionic.Zip;
using Newtonsoft.Json.Linq;

namespace MiscMods;

// ゲーム本体の公式マップ (Package/_Elona/Map) が既定で配置するキャラを zoneCharas.csv に書き出す。
// コードで追加されるキャラ (Zone_Aquli の mamani など) やランダム出現は対象外。
internal static class ZoneCharaExport
{
  private sealed class MapFile
  {
    public string Path;
    public string Name;
    public int Lv;
    public bool Festival;
  }

  public static void Run(SourceManager sources, string dir)
  {
    var charaIds = new HashSet<string>(sources.charas.rows.Select(r => r.id));
    var mapDir = CorePath.ZoneSave;
    var allFiles = Directory.Exists(mapDir)
      ? Directory.GetFiles(mapDir).Select(Path.GetFileName).ToList()
      : new List<string>();
    allFiles.Sort(StringComparer.Ordinal);

    var cache = new Dictionary<string, List<(string Chara, int X, int Z)>>();
    var rowCount = 0;
    var fileCount = 0;
    var path = Path.Combine(dir, "zoneCharas.csv");
    using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
    writer.WriteLine("zone,lv,file,festival,chara,x,z");
    foreach (var zone in sources.zones.rows)
    {
      if (zone.idFile == null)
      {
        continue;
      }
      foreach (var file in zone.idFile)
      {
        if (string.IsNullOrEmpty(file))
        {
          continue;
        }
        foreach (var mapFile in FindMapFiles(mapDir, allFiles, file))
        {
          if (!cache.TryGetValue(mapFile.Path, out var charas))
          {
            charas = ReadCharas(mapFile.Path, charaIds);
            cache[mapFile.Path] = charas;
            if (charas != null)
            {
              fileCount++;
            }
          }
          if (charas == null)
          {
            continue;
          }
          foreach (var (chara, x, z) in charas)
          {
            writer.WriteLine(string.Join(",", new[]
            {
              CsvExport.Escape(zone.id),
              mapFile.Lv.ToString(),
              CsvExport.Escape(mapFile.Name),
              mapFile.Festival ? "1" : "0",
              CsvExport.Escape(chara),
              x.ToString(),
              z.ToString(),
            }));
            rowCount++;
          }
        }
      }
    }
    MiscMods.Log($"zoneCharas: {rowCount} rows from {fileCount} files");
  }

  // 基底の .z を先頭に、残り (フロア違いの .z と festival の .s) を名前の序数順で返す。
  // derphy_whore.z のように別マップの名前が前方一致しても、_F<数字> 形式でなければ拾わない。
  private static IEnumerable<MapFile> FindMapFiles(string mapDir, List<string> allFiles, string file)
  {
    var baseName = file + ".z";
    if (allFiles.Contains(baseName))
    {
      yield return new MapFile { Path = Path.Combine(mapDir, baseName), Name = file, Lv = 0, Festival = false };
    }
    var pattern = new Regex("^" + Regex.Escape(file) + @"(?:_F(-?\d+))?(_festival)?\.(?:z|s)$");
    foreach (var name in allFiles)
    {
      var m = pattern.Match(name);
      if (!m.Success || name == baseName)
      {
        continue;
      }
      var festival = m.Groups[2].Success;
      if (festival != name.EndsWith(".s", StringComparison.Ordinal) || (!festival && !m.Groups[1].Success))
      {
        continue;
      }
      var lv = m.Groups[1].Success ? int.Parse(m.Groups[1].Value) : 0;
      yield return new MapFile { Path = Path.Combine(mapDir, name), Name = Path.GetFileNameWithoutExtension(name), Lv = lv, Festival = festival };
    }
  }

  private static List<(string Chara, int X, int Z)> ReadCharas(string path, HashSet<string> charaIds)
  {
    try
    {
      var root = JObject.Parse(ReadJson(path));
      var result = new List<(string, int, int)>();
      var cards = Values(root["serializedCards"]?["cards"]);
      if (cards == null)
      {
        return result;
      }
      foreach (var card in cards)
      {
        var ints = Values(card["ints"]);
        var strs = Values(card["strs"]);
        if (ints == null || strs == null || ints.Count < 7 || strs.Count < 1)
        {
          continue;
        }
        var idV = (int)ints[3];
        var id = idV != 0 ? idV.ToString() : (string)strs[0];
        if (id == null || !charaIds.Contains(id))
        {
          continue;
        }
        result.Add((id, (int)ints[5], (int)ints[6]));
      }
      return result;
    }
    catch (Exception e)
    {
      MiscMods.Log($"zoneCharas: failed to read {path}: {e}");
      return null;
    }
  }

  // Newtonsoft は配列を {"$id":..,"$values":[..]} で包むことがある。
  private static JArray Values(JToken token)
  {
    if (token is JObject obj)
    {
      token = obj["$values"];
    }
    return token as JArray;
  }

  // IO.LoadFile<ZoneExportData> はゲームのオブジェクトを生成してしまい、ゲーム初期化前には使えない。
  // 圧縮の判定と展開だけ IO.IsCompressed / IO.Decompress に任せ、JSON は JObject で読む。
  private static string ReadJson(string path)
  {
    if (!IsZip(path))
    {
      return ReadText(path);
    }
    var tempDir = Path.Combine(Path.GetTempPath(), "ElinMiscMod_" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(tempDir);
    try
    {
      using (var zip = ZipFile.Read(path))
      {
        var entry = zip["export"];
        if (entry == null)
        {
          throw new InvalidDataException("no export entry");
        }
        entry.Extract(tempDir, ExtractExistingFileAction.OverwriteSilently);
      }
      return ReadText(Path.Combine(tempDir, "export"));
    }
    finally
    {
      try
      {
        Directory.Delete(tempDir, true);
      }
      catch (Exception e)
      {
        MiscMods.Log("zoneCharas: failed to delete temp dir: " + e.Message);
      }
    }
  }

  private static string ReadText(string path)
  {
    var text = IO.IsCompressed(path) ? IO.Decompress(path) : File.ReadAllText(path);
    return text.TrimStart('﻿');
  }

  private static bool IsZip(string path)
  {
    using var stream = File.OpenRead(path);
    return stream.ReadByte() == 'P' && stream.ReadByte() == 'K';
  }
}
