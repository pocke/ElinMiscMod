using System.Collections.Generic;
using System.Linq;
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

    var store = ContainerLayoutStore.Load();
    store.Set(WorldKey, ResolutionKey, rects);
    store.Save();

    Say($"Recorded {rects.Count} container windows for {ResolutionKey}");
  }

  internal static void Restore()
  {
    var rects = ContainerLayoutStore.Load().Get(WorldKey, ResolutionKey);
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
    foreach (var container in Containers().ToList())
    {
      var saveData = container.c_windowSaveData;
      if (saveData == null || !rects.TryGetValue(container.uid.ToString(), out var rect))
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

    if (inventoryOpen)
    {
      EClass.ui.ToggleInventory();
    }

    Say($"Restored {count} container windows for {ResolutionKey}");
  }

  private static void Say(string message)
  {
    Msg.Say(message);
    MiscMods.Log(message);
  }
}
