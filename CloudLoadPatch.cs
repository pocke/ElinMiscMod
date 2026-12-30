using System;
using System.Diagnostics;
using System.IO;
using HarmonyLib;

namespace MiscMods;

internal static class CloudLoadWork
{
  // Outside "Cloud Save/", which the game lists as worlds.
  internal static string Root => CorePath.RootData + "MiscModsCloudLoad";

  internal static void Recover()
  {
    try
    {
      var restored = CloudLoadArchive.Recover(
        Root, e => MiscMods.Log($"Failed to restore a folder of an interrupted load in {Root}: {e}"));
      foreach (var folder in restored)
      {
        MiscMods.Log($"Restored the folder of an interrupted load: {folder}");
      }
    }
    catch (Exception e)
    {
      MiscMods.Log($"Failed to restore the folders of interrupted loads in {Root}: {e}");
    }
  }
}

[HarmonyPatch(typeof(GameIO), nameof(GameIO.TryLoadSteamCloud))]
internal static class CloudLoadPatch
{
  private static bool Prefix(string pathSave, ref bool __result)
  {
    if (!File.Exists(pathSave + "/cloud.zip"))
    {
      return true;
    }

    var watch = Stopwatch.StartNew();
    CloudLoadResult result;
    try
    {
      result = CloudLoadArchive.Load(pathSave, CloudLoadWork.Root, CloudSaveRecords.Store);
    }
    catch (Exception e)
    {
      MiscMods.Log($"Falling back to the original extraction of {pathSave}: {e}");
      return true;
    }

    // Nothing below may hand over to the original method: it would delete a folder whose zip is broken.
    __result = true;
    if (result.RecordError != null)
    {
      MiscMods.Log($"Failed to update the record of {pathSave}: {result.RecordError}");
    }
    if (result.Kind == CloudLoadKind.BrokenZip)
    {
      MiscMods.Log($"Loading the folder of {pathSave} as it is, cloud.zip is broken: {result.ZipError}");
      EClass.ui.Say($"cloud.zip is broken. Loading the data in the save folder instead.\n{pathSave}");
      return false;
    }
    if (result.PatchError != null)
    {
      MiscMods.Log($"Extracted the whole cloud.zip after failing to update {pathSave}: {result.PatchError}");
    }
    MiscMods.Log($"Loaded cloud.zip ({result.Kind}, wrote {result.Written}, deleted {result.Deleted}) in {watch.ElapsedMilliseconds} ms");
    return false;
  }
}
