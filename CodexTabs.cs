using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace MiscMods;

public class CodexTabs : MonoBehaviour
{
  public enum Mode
  {
    Owned,
    NotOwned,
    FigureAvailable,
  }

  private const float TopMargin = 18f;
  private const float Height = 32f;
  private const float Spacing = 4f;
  private static readonly Color SelectedColor = new(0.95f, 0.6f, 0.2f, 0.3f);
  private static readonly Vector2 FrameInset = new(6f, 5f);

  public Mode Current { get; private set; } = Mode.Owned;

  private readonly Dictionary<string, CodexCreature> unregistered = new();

  // Returns the same instance for an id: UIDynamicList.RefreshHighlight finds the selected row by reference,
  // and the list is built again when the window is resized.
  public CodexCreature Unregistered(string id)
  {
    if (!unregistered.TryGetValue(id, out var creature))
    {
      unregistered[id] = creature = new CodexCreature { id = id };
    }
    return creature;
  }

  public void Build(ContentCodex codex)
  {
    var scroll = (RectTransform)codex.list.dsv.transform;
    var top = scroll.offsetMax.y - TopMargin;

    var bar = new GameObject("CodexTabs", typeof(RectTransform));
    var rect = (RectTransform)bar.transform;
    rect.SetParent(scroll.parent, worldPositionStays: false);
    rect.anchorMin = new Vector2(0f, 1f);
    rect.anchorMax = new Vector2(1f, 1f);
    rect.pivot = new Vector2(0.5f, 1f);
    rect.offsetMin = new Vector2(scroll.offsetMin.x, top - Height);
    rect.offsetMax = new Vector2(scroll.offsetMax.x, top);
    bar.AddComponent<LayoutElement>().ignoreLayout = true;
    scroll.offsetMax = new Vector2(scroll.offsetMax.x, top - Height - Spacing);

    var layout = bar.AddComponent<HorizontalLayoutGroup>();
    layout.childControlWidth = true;
    layout.childControlHeight = true;
    layout.childForceExpandWidth = true;
    layout.childForceExpandHeight = true;

    // Awake initializes the group with the children it has at that moment, so add it while there are none.
    // Otherwise the first tab is already selected by the time the tab colors are set, and keeps the general colors.
    var group = bar.AddComponent<UISelectableGroup>();

    foreach (var label in Labels())
    {
      var button = Instantiate(codex.buttonTake, rect);
      // The clone keeps the persistent listener of the prefab, which RemoveAllListeners does not remove.
      button.onClick = new Button.ButtonClickedEvent();
      button.mainText.SetText(label);
      button.imageCheck = AddSelectedBackground(button);
      var element = button.GetOrCreate<LayoutElement>();
      element.minWidth = 0f;
      element.preferredWidth = 0f;
      element.flexibleWidth = 1f;
      button.SetActive(true);
    }

    group.colorType = UISelectableGroup.ColorType.Tab;
    group.SetColors();
    group.Init(0, index =>
    {
      Current = (Mode)index;
      codex.RefreshList();
    });
  }

  // The sprite of buttonTake is a frame that is transparent inside, so the tint UISelectableGroup puts on it is hardly visible.
  private static Image AddSelectedBackground(UIButton button)
  {
    var background = new GameObject("Selected", typeof(RectTransform));
    var rect = (RectTransform)background.transform;
    rect.SetParent(button.transform, worldPositionStays: false);
    rect.SetAsFirstSibling();
    rect.anchorMin = Vector2.zero;
    rect.anchorMax = Vector2.one;
    rect.offsetMin = FrameInset;
    rect.offsetMax = -FrameInset;
    background.AddComponent<LayoutElement>().ignoreLayout = true;

    var image = background.AddComponent<Image>();
    image.color = SelectedColor;
    image.raycastTarget = false;
    background.SetActive(false);
    return image;
  }

  private static string[] Labels()
  {
    return Lang.isJP
      ? new[] { "所持", "未所持", "剥製を貰える" }
      : new[] { "Owned", "Not owned", "Figure available" };
  }
}

[HarmonyPatch]
public static class CodexTabsPatch
{
  [HarmonyPrefix, HarmonyPatch(typeof(ContentCodex), nameof(ContentCodex.OnSwitchContent))]
  public static void ContentCodex_OnSwitchContent_Prefix(ContentCodex __instance)
  {
    if (__instance.GetComponent<CodexTabs>() == null)
    {
      __instance.gameObject.AddComponent<CodexTabs>().Build(__instance);
    }
  }

  [HarmonyPostfix, HarmonyPatch(typeof(ContentCodex), nameof(ContentCodex.RefreshList))]
  public static void ContentCodex_RefreshList_Postfix(ContentCodex __instance)
  {
    var tabs = __instance.GetComponent<CodexTabs>();
    if (tabs == null || tabs.Current == CodexTabs.Mode.Owned)
    {
      return;
    }

    var list = __instance.list;
    var callbacks = (UIList.Callback<CodexCreature, ButtonGrid>)list.callbacks;
    callbacks.onList = delegate
    {
      foreach (var creature in Creatures(tabs))
      {
        list.Add(creature);
      }
    };
    __instance.currentCodex = null;
    list.List();

    var any = list.objects.Count > 0;
    if (any)
    {
      list.dsv.scrollByItemIndex(0);
      list.Select(list.objects[0], invoke: true);
      __instance.currentCodex = list.objects[0] as CodexCreature;
    }
    __instance.transInfo.SetActive(any);
    __instance.buttonTake.SetActive(any && __instance.currentCodex.numCard > 0);
  }

  [HarmonyPostfix, HarmonyPatch(typeof(ContentCodex), nameof(ContentCodex.RefreshInfo))]
  public static void ContentCodex_RefreshInfo_Postfix(ContentCodex __instance)
  {
    if (__instance.currentCodex != null)
    {
      __instance.buttonTake.SetActive(__instance.currentCodex.numCard > 0);
    }
  }

  private static IEnumerable<CodexCreature> Creatures(CodexTabs tabs)
  {
    var creatures = EClass.player.codex.creatures;
    foreach (var row in EClass.sources.charas.map.Values.Where(CanHaveCard).OrderBy(r => r._id))
    {
      // CodexManager.GetOrCreate would add an entry to the save data and make CodexManager.Has return true.
      if (!creatures.TryGetValue(row.id, out var creature))
      {
        creature = tabs.Unregistered(row.id);
      }

      var listed = tabs.Current == CodexTabs.Mode.NotOwned ? creature.numCard <= 0 : !creature.droppedCard;
      if (listed)
      {
        yield return creature;
      }
    }
  }

  // The LV limit is the one of Affinity.CanGiveCard. Charas with idActor never drop a card when killed.
  private static bool CanHaveCard(SourceChara.Row row)
  {
    return !row.HasTag(CTAG.noRandomProduct) && (row.idActor.IsEmpty() || row.LV < 10000);
  }
}
