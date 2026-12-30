using System;
using System.Diagnostics;
using System.IO;
using HarmonyLib;

namespace MiscMods;

internal static class CloudSaveRecords
{
  internal static CloudSaveRecordStore Store => new(Path.Combine(
    Path.GetDirectoryName(typeof(CloudSaveRecords).Assembly.Location),
    "CloudSaveRecords"));
}

[HarmonyPatch(typeof(GameIO), nameof(GameIO.PrepareSteamCloud))]
internal static class CloudSavePatch
{
  private static bool Prefix(string id, string path)
  {
    var folder = string.IsNullOrEmpty(path) ? CorePath.RootSaveCloud + "/" + id : path;
    try
    {
      var watch = Stopwatch.StartNew();
      var result = CloudSaveArchive.Save(folder, CorePath.RootSaveCloud + "/cloud.zip", CloudSaveRecords.Store);
      if (result.KeptZip)
      {
        MiscMods.Log($"Kept cloud.zip of {id}: the folder has no game.txt");
      }
      else
      {
        MiscMods.Log($"Zipped {result.FileCount} files of {id} in {watch.ElapsedMilliseconds} ms");
      }
      if (result.RecordError != null)
      {
        MiscMods.Log($"Failed to record the zip of {id}: {result.RecordError}");
      }
      return false;
    }
    catch (Exception e)
    {
      MiscMods.Log($"Falling back to the original zip of {id}: {e}");
      return !CloudSaveArchive.ZipIsTheOnlyCopy(folder);
    }
  }
}

[HarmonyPatch(typeof(GameIO), nameof(GameIO.MakeBackup))]
internal static class CloudBackupPatch
{
  // The cloud save folder being backed up, spelled as MakeBackup passes it to IO.CopyDir.
  internal static string Source { get; private set; }

  private static void Prefix(GameIndex index)
  {
    Source = index.cloud ? CorePath.RootSaveCloud + index.id + "/" : null;
  }

  private static void Finalizer()
  {
    Source = null;
  }
}

[HarmonyPatch(typeof(IO), nameof(IO.CopyDir))]
internal static class CloudBackupCopyPatch
{
  private static bool Prefix(string sourceDirectory, string targetDirectory)
  {
    if (sourceDirectory != CloudBackupPatch.Source)
    {
      return true;
    }

    try
    {
      var watch = Stopwatch.StartNew();
      if (CloudSaveArchive.TryCopyBackup(sourceDirectory, targetDirectory, CloudSaveRecords.Store))
      {
        MiscMods.Log($"Backed up cloud.zip and index.txt in {watch.ElapsedMilliseconds} ms");
        return false;
      }
      MiscMods.Log("Copying every file for the backup: cloud.zip does not match the last save");
    }
    catch (Exception e)
    {
      MiscMods.Log($"Copying every file for the backup: {e}");
    }
    return true;
  }
}
