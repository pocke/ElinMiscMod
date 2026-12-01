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

// world key -> resolution key -> container uid -> rect
internal class ContainerLayoutStore
{
  private static readonly string FilePath = Path.Combine(
    Path.GetDirectoryName(typeof(ContainerLayoutStore).Assembly.Location),
    "ContainerLayout.json");

  private Dictionary<string, Dictionary<string, Dictionary<string, ContainerWindowRect>>> data;

  private ContainerLayoutStore(Dictionary<string, Dictionary<string, Dictionary<string, ContainerWindowRect>>> data)
  {
    this.data = data;
  }

  internal static ContainerLayoutStore Load()
  {
    if (!File.Exists(FilePath))
    {
      return new ContainerLayoutStore(new());
    }

    var json = File.ReadAllText(FilePath);
    var data = JsonConvert.DeserializeObject<Dictionary<string, Dictionary<string, Dictionary<string, ContainerWindowRect>>>>(json);
    return new ContainerLayoutStore(data ?? new());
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
    File.WriteAllText(FilePath, JsonConvert.SerializeObject(data, Formatting.Indented));
  }
}
