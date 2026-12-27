using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Ionic.Zip;
using Newtonsoft.Json.Linq;

namespace MiscMods;

internal static class ZoneCardExport
{
  private sealed class MapFile
  {
    public string Path;
    public string Name;
    public int Lv;
    public bool Festival;
  }

  private sealed class MapCards
  {
    public readonly List<(string Chara, int X, int Z)> Charas = new();
    public List<(string Thing, string Material, bool Hidden, int Count)> Things;
  }

  private sealed class IdTables
  {
    public HashSet<string> CharaIds;
    public Dictionary<string, bool> FixedMaterialByThingId;
    public Dictionary<int, string> MaterialAliasById;
  }

  // ボス階は Zone の各サブクラスが idExport をコード内の名前に差し替えるので、zones の idFile からは辿れない。
  private static readonly Dictionary<string, (int Lv, string File)> BossMaps = new()
  {
    ["cursed_manor_dungeon"] = (-6, "cursed_manor_boss"),
    ["cave_dead"] = (-6, "boss_dead"),
    ["curryruin_dungeon"] = (-5, "curry_boss"),
    ["oldkeep_dungeon"] = (-5, "curry_boss"),
    ["temple_undersea"] = (-5, "lurie_boss"),
    ["vernis_mine"] = (-8, "vernis_mine_boss"),
  };

  public static void Run(SourceManager sources, string dir)
  {
    var maps = ReadMaps(sources);
    WriteCsv(dir, "zoneCharas", "zone,lv,file,festival,chara,x,z", maps, map =>
      map.Charas.Select(c => new[] { CsvExport.Escape(c.Chara), c.X.ToString(), c.Z.ToString() }));
    WriteCsv(dir, "zoneThings", "zone,lv,file,festival,thing,material,hidden,count", maps, map =>
      map.Things.Select(t => new[]
      {
        CsvExport.Escape(t.Thing),
        CsvExport.Escape(t.Material),
        t.Hidden ? "1" : "0",
        t.Count.ToString(),
      }));
  }

  private static List<(string Zone, MapFile File, MapCards Cards)> ReadMaps(SourceManager sources)
  {
    // SourceManager.Init の前なので sources.*.map はまだ空。rows から引く。
    var ids = new IdTables
    {
      CharaIds = new HashSet<string>(sources.charas.rows.Select(r => r.id)),
      FixedMaterialByThingId = new Dictionary<string, bool>(),
      MaterialAliasById = new Dictionary<int, string>(),
    };
    foreach (var row in sources.things.rows)
    {
      ids.FixedMaterialByThingId[row.id] = row.fixedMaterial;
    }
    foreach (var row in sources.materials.rows)
    {
      ids.MaterialAliasById[row.id] = row.alias;
    }

    var mapDir = CorePath.ZoneSave;
    var allFiles = Directory.Exists(mapDir)
      ? Directory.GetFiles(mapDir).Select(Path.GetFileName).ToList()
      : new List<string>();
    allFiles.Sort(StringComparer.Ordinal);

    var cache = new Dictionary<string, MapCards>();
    var result = new List<(string, MapFile, MapCards)>();
    foreach (var zone in sources.zones.rows)
    {
      foreach (var mapFile in FindZoneMapFiles(mapDir, allFiles, zone))
      {
        if (!cache.TryGetValue(mapFile.Path, out var cards))
        {
          cards = ReadCards(mapFile.Path, ids);
          cache[mapFile.Path] = cards;
        }
        if (cards != null)
        {
          result.Add((zone.id, mapFile, cards));
        }
      }
    }
    MiscMods.Log($"zoneCards: read {cache.Values.Count(c => c != null)} files");
    return result;
  }

  private static void WriteCsv(
    string dir,
    string name,
    string header,
    List<(string Zone, MapFile File, MapCards Cards)> maps,
    Func<MapCards, IEnumerable<string[]>> toRows)
  {
    try
    {
      var rowCount = 0;
      using var writer = new StreamWriter(Path.Combine(dir, name + ".csv"), false, new UTF8Encoding(false));
      writer.WriteLine(header);
      foreach (var (zone, mapFile, cards) in maps)
      {
        var prefix = string.Join(",", new[]
        {
          CsvExport.Escape(zone),
          mapFile.Lv.ToString(),
          CsvExport.Escape(mapFile.Name),
          mapFile.Festival ? "1" : "0",
        });
        foreach (var row in toRows(cards))
        {
          writer.WriteLine(prefix + "," + string.Join(",", row));
          rowCount++;
        }
      }
      MiscMods.Log($"{name}: {rowCount} rows");
    }
    catch (Exception e)
    {
      MiscMods.Log($"{name} export failed: {e}");
    }
  }

  private static IEnumerable<MapFile> FindZoneMapFiles(string mapDir, List<string> allFiles, SourceZone.Row zone)
  {
    // Zone.idExport は idFile[fileVariation] を使うが、fileVariation に代入するコードは無く常に 0。
    var file = zone.idFile?.FirstOrDefault();
    if (!string.IsNullOrEmpty(file))
    {
      foreach (var mapFile in FindMapFiles(mapDir, allFiles, file))
      {
        yield return mapFile;
      }
    }
    if (!BossMaps.TryGetValue(zone.id, out var boss))
    {
      yield break;
    }
    var bossName = boss.File + ".z";
    if (!allFiles.Contains(bossName))
    {
      MiscMods.Log($"zoneCards: boss map {bossName} of {zone.id} is missing");
      yield break;
    }
    yield return new MapFile { Path = Path.Combine(mapDir, bossName), Name = boss.File, Lv = boss.Lv, Festival = false };
  }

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

  private static MapCards ReadCards(string path, IdTables ids)
  {
    try
    {
      var root = JObject.Parse(ReadJson(path));
      var result = new MapCards();
      var thingCounts = new Dictionary<(string Thing, string Material, bool Hidden), int>();
      foreach (var card in Values(root["serializedCards"]?["cards"]) ?? new JArray())
      {
        var ints = Values(card["ints"]);
        var strs = Values(card["strs"]);
        // SerializedCards.Restore はこの長さに満たないカードを捨てる。
        if (ints == null || strs == null || ints.Count < 20 || strs.Count < 10)
        {
          continue;
        }
        var idV = (int)ints[3];
        var id = idV != 0 ? idV.ToString() : (string)strs[0];
        if (id == null)
        {
          continue;
        }
        if (ids.CharaIds.Contains(id))
        {
          result.Charas.Add((id, (int)ints[5], (int)ints[6]));
          continue;
        }
        if (!ids.FixedMaterialByThingId.TryGetValue(id, out var fixedMaterial))
        {
          continue;
        }
        // Card の _bits1 の 9 が isHidden、14 が isMasked。isMasked のアイテムは通常のプレイでは描画されない。
        var bits1 = (int)ints[13];
        if ((bits1 & (1 << 14)) != 0)
        {
          continue;
        }
        var hidden = (bits1 & (1 << 9)) != 0 || HasHiddenTag((string)strs[3]);
        var material = fixedMaterial ? "" : MaterialAlias((int)ints[4], ids);
        var key = (id, material, hidden);
        thingCounts.TryGetValue(key, out var count);
        thingCounts[key] = count + 1;
      }
      result.Things = thingCounts
        .OrderBy(p => p.Key.Thing, StringComparer.Ordinal)
        .ThenBy(p => p.Key.Material, StringComparer.Ordinal)
        .ThenBy(p => p.Key.Hidden)
        .Select(p => (p.Key.Thing, p.Key.Material, p.Key.Hidden, p.Value))
        .ToList();
      return result;
    }
    catch (Exception e)
    {
      MiscMods.Log($"zoneCards: failed to read {path}: {e}");
      return null;
    }
  }

  // -1 は標準素材のまま。表に無い id は、ゲーム (Card.ChangeMaterial) が id 1 の素材にする。
  private static string MaterialAlias(int idMat, IdTables ids)
  {
    if (idMat == -1)
    {
      return "";
    }
    return ids.MaterialAliasById.TryGetValue(idMat, out var alias) ? alias : ids.MaterialAliasById[1];
  }

  // SerializedCards.Restore はタグを順に適用し、EditorTag に変換できないタグがあると残りを捨てる。
  private static bool HasHiddenTag(string tags)
  {
    if (string.IsNullOrEmpty(tags))
    {
      return false;
    }
    try
    {
      foreach (var tag in tags.Split(','))
      {
        if (tag.ToEnum<EditorTag>() == EditorTag.Hidden)
        {
          return true;
        }
      }
    }
    catch (Exception)
    {
      return false;
    }
    return false;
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
        MiscMods.Log("zoneCards: failed to delete temp dir: " + e.Message);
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
