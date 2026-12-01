using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace MiscMods;

internal class ContainerWindowRect
{
  public float x;
  public float y;
  public float w;
  public float h;
  public int anchor;
}

internal class ContainerLayoutStore
{
  private static string FilePath => Path.Combine(
    Path.GetDirectoryName(typeof(ContainerLayoutStore).Assembly.Location),
    "ContainerLayout.json");

  // world key -> resolution key -> container uid -> rect
  private readonly Dictionary<string, Dictionary<string, Dictionary<string, ContainerWindowRect>>> data;

  private ContainerLayoutStore(Dictionary<string, Dictionary<string, Dictionary<string, ContainerWindowRect>>> data)
  {
    this.data = data;
  }

  // Throws on unreadable or malformed files so that the caller never overwrites them.
  internal static ContainerLayoutStore Load()
  {
    if (!File.Exists(FilePath))
    {
      return new ContainerLayoutStore(new());
    }

    var json = File.ReadAllText(FilePath);
    var loaded = JsonConvert.DeserializeObject<Dictionary<string, Dictionary<string, Dictionary<string, ContainerWindowRect>>>>(json);
    var data = new Dictionary<string, Dictionary<string, Dictionary<string, ContainerWindowRect>>>();
    foreach (var world in loaded ?? new())
    {
      if (world.Value == null)
      {
        continue;
      }
      var resolutions = new Dictionary<string, Dictionary<string, ContainerWindowRect>>();
      foreach (var resolution in world.Value)
      {
        if (resolution.Value == null)
        {
          continue;
        }
        var rects = new Dictionary<string, ContainerWindowRect>();
        foreach (var rect in resolution.Value)
        {
          if (rect.Value != null)
          {
            rects[rect.Key] = rect.Value;
          }
        }
        resolutions[resolution.Key] = rects;
      }
      data[world.Key] = resolutions;
    }
    return new ContainerLayoutStore(data);
  }

  internal Dictionary<string, ContainerWindowRect> Get(string worldKey, string resolutionKey)
  {
    if (data.TryGetValue(worldKey, out var resolutions) && resolutions.TryGetValue(resolutionKey, out var rects))
    {
      return rects;
    }
    return null;
  }

  internal void Set(string worldKey, string resolutionKey, Dictionary<string, ContainerWindowRect> rects)
  {
    if (!data.TryGetValue(worldKey, out var resolutions))
    {
      resolutions = new();
      data[worldKey] = resolutions;
    }
    resolutions[resolutionKey] = rects;
  }

  internal void Save()
  {
    var tmpPath = FilePath + ".tmp";
    File.WriteAllText(tmpPath, JsonConvert.SerializeObject(data, Formatting.Indented));
    if (File.Exists(FilePath))
    {
      File.Replace(tmpPath, FilePath, null);
    }
    else
    {
      File.Move(tmpPath, FilePath);
    }
  }
}
