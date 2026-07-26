using System.IO;
using Steamworks;

namespace MiscMods;

public static class RecordVersion
{
  public static void Run()
  {
    if (ExportConfig.IsDepotExport)
    {
      MiscMods.Log("RecordVersion skipped: exporting a depot build");
      return;
    }

    var versionString = version();
    var branch = isNightly() ? "nightly" : "EA";
    File.WriteAllText(Path.Combine(ExportConfig.VersionsDir, branch), versionString);
  }

  private static string version()
  {
    return EClass.core.version.GetText();
  }

  private static bool isNightly()
  {
    var pchName = "public";
    SteamApps.GetCurrentBetaName(out pchName, 128);
    return pchName == "nightly";
  }
}
