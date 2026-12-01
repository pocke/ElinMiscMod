using System;
using System.Collections.Generic;
using UnityEngine;

namespace MiscMods;

internal static class ContainerLayout
{
  private static string WorldKey => $"{Game.id}:{EClass.game.seed}";
  private static string ResolutionKey => $"{Screen.width}x{Screen.height}";

  private static IEnumerable<Thing> Containers()
  {
    return EClass.pc.things.List(t => t.trait.IsContainer);
  }

  internal static void Record()
  {
    var store = LoadStore();
    if (store == null)
    {
      return;
    }

    foreach (var layer in EClass.ui.layerFloat.layers)
    {
      foreach (var window in layer.GetComponentsInDirectChildren<Window>())
      {
        window.UpdateSaveData();
      }
    }

    var rects = new Dictionary<string, ContainerWindowRect>();
    foreach (var container in Containers())
    {
      var saveData = container.c_windowSaveData;
      if (saveData == null)
      {
        continue;
      }
      rects[container.uid.ToString()] = new ContainerWindowRect
      {
        x = saveData.x,
        y = saveData.y,
        w = saveData.w,
        h = saveData.h,
        anchor = (int)saveData.anchor,
      };
    }

    try
    {
      store.Set(WorldKey, ResolutionKey, rects);
      store.Save();
    }
    catch (Exception e)
    {
      Say($"Failed to save container layout: {e.Message}");
      return;
    }

    Say($"Recorded {rects.Count} container windows for {ResolutionKey}");
  }

  internal static void Restore()
  {
    var store = LoadStore();
    if (store == null)
    {
      return;
    }

    var rects = store.Get(WorldKey, ResolutionKey);
    if (rects == null)
    {
      Say($"No container layout recorded for {ResolutionKey}");
      return;
    }

    var inventoryOpen = EClass.ui.IsInventoryOpen;
    if (inventoryOpen)
    {
      if (InvOwner.HasTrader)
      {
        Say("Cannot restore container layout while trading");
        return;
      }
      // Closing the windows runs Window.OnKill -> UpdateSaveData, which overwrites saveData with the current rect.
      EClass.ui.ToggleInventory();
    }

    var count = 0;
    try
    {
      foreach (var container in Containers())
      {
        var saveData = container.c_windowSaveData;
        if (saveData == null || !rects.TryGetValue(container.uid.ToString(), out var rect) || !IsValid(rect))
        {
          continue;
        }
        saveData.x = rect.x;
        saveData.y = rect.y;
        saveData.w = rect.w;
        saveData.h = rect.h;
        saveData.anchor = (RectPosition)rect.anchor;
        count++;
      }
    }
    finally
    {
      // ToggleInventory would close again instead of opening when an ally's inventory window is still open.
      if (inventoryOpen)
      {
        EClass.ui.OpenFloatInv();
      }
    }

    Say($"Restored {count} container windows for {ResolutionKey}");
  }

  private static ContainerLayoutStore LoadStore()
  {
    try
    {
      return ContainerLayoutStore.Load();
    }
    catch (Exception e)
    {
      Say($"Failed to read ContainerLayout.json: {e.Message}");
      return null;
    }
  }

  private static bool IsValid(ContainerWindowRect rect)
  {
    return IsFinite(rect.x) && IsFinite(rect.y)
      && IsFinite(rect.w) && rect.w > 0
      && IsFinite(rect.h) && rect.h > 0
      && Enum.IsDefined(typeof(RectPosition), rect.anchor);
  }

  private static bool IsFinite(float value)
  {
    return !float.IsNaN(value) && !float.IsInfinity(value);
  }

  private static void Say(string message)
  {
    Msg.SayRaw(message);
    MiscMods.Log(message);
  }
}
