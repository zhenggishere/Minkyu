using CustomAlbums.Core;
using HarmonyLib;
using Il2Cpp;
using Il2CppAssets.Scripts.Database;
using Il2CppAssets.Scripts.GameCore;
using Il2CppAssets.Scripts.GameCore.Managers;
using Il2CppAssets.Scripts.Structs;
using Il2CppFormulaBase;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace CustomAlbums.Android;

internal static class CustomDialogue
{
    private static bool activeCustomDialogue;
    private static bool version2;
    private static int index;
    private static Color[] bgColors;
    private static readonly HashSet<int> optimizedControls = new();

    internal static void Reset() => index = 0;

    internal static void Clear()
    {
        activeCustomDialogue = false;
        version2 = false;
        bgColors = null;
        index = 0;
        optimizedControls.Clear();
    }

    internal static void Load(AlbumRecord album, int difficulty, StageInfo stage)
    {
        Clear();
        if (!Mod.DialogueEnabled) return;
        try
        {
            var talkName = "map" + difficulty + ".talk";
            JObject dialogue;
            lock (album.Archive)
            {
                if (!album.Archive.Assets.Any(a => a.Name == talkName)) return;
                album.CheckUnchanged();
                dialogue = ChartMedia.ReadDialogue(album.Archive, difficulty);
            }
            if (dialogue == null) return;
            version2 = dialogue.Value<int?>("version") == 2;
            dialogue.Remove("version");

            var language = DataHelper.userLanguage;
            string selectedKey = null;
            if (!string.IsNullOrEmpty(language) && dialogue[language] is JArray) selectedKey = language;
            else if (dialogue["English"] is JArray) selectedKey = "English";
            else
            {
                foreach (var prop in dialogue.Properties())
                {
                    if (prop.Value is JArray) { selectedKey = prop.Name; break; }
                }
            }
            if (selectedKey == null) return;

            // Only serialize and pass the single active language into IL2CPP GameDialogArgs.Load.
            // Charts like Override pack 5 languages (~2.2 MB / 4,662 events); trimming cuts load time and RAM by ~80%.
            var targetKey = !string.IsNullOrEmpty(language) ? language : selectedKey;
            var selectedArray = dialogue[selectedKey];
            dialogue.Remove(selectedKey);
            var filtered = new JObject { [targetKey] = selectedArray };
            stage.dialogEvents = GameDialogArgs.Load(filtered.ToString(Formatting.None));
            if (stage.dialogEvents == null || !stage.dialogEvents.ContainsKey(targetKey)) return;

            var events = stage.dialogEvents[targetKey];
            if (events == null || events.Count == 0) return;

            if (version2)
            {
                var count = events.Count;
                bgColors = new Color[count];
                for (var i = 0; i < count; i++)
                    bgColors[i] = events[i].bgColor;
            }
            activeCustomDialogue = true;
            Mod.Log.Msg("CA_DIALOGUE_LOADED events=" + events.Count);
        }
        catch (Exception ex)
        {
            Clear();
            stage.dialogEvents = null;
            Mod.Log.Warning("Custom dialogue skipped: " + ex.Message);
        }
    }

    internal static void Show(DialogSubControl control)
    {
        if (!activeCustomDialogue || !Mod.DialogueEnabled || control == null) return;
        if (optimizedControls.Add(control.GetInstanceID()))
        {
            // Dialogue background overlays never need touch raycasting; skipping giant animated boxes (e.g. Override)
            // reduces GraphicRaycaster work on every rhythm tap.
            if (control.m_BgImg != null) control.m_BgImg.raycastTarget = false;
        }
        if (!version2 || bgColors == null || index >= bgColors.Length) return;
        if (control.m_BgImg != null) control.m_BgImg.color = bgColors[index];
        index++;
    }
}

[HarmonyPatch(typeof(DialogSubControl), nameof(DialogSubControl.PlayDialogAnim))]
internal static class CustomDialogueColor
{
    private static void Prefix(DialogSubControl __instance) => CustomRecords.Guard(() => CustomDialogue.Show(__instance));
}

[HarmonyPatch(typeof(StageBattleComponent), nameof(StageBattleComponent.GameRestart))]
internal static class CustomDialogueRestart
{
    private static void Prefix() => CustomRecords.Guard(CustomDialogue.Reset);
}

[HarmonyPatch(typeof(StageBattleComponent), nameof(StageBattleComponent.Exit))]
internal static class CustomDialogueExit
{
    private static void Prefix() => CustomRecords.Guard(CustomDialogue.Clear);
}

[HarmonyPatch(typeof(StatisticsManager), nameof(StatisticsManager.OnBattleEnd))]
internal static class CustomDialogueEnd
{
    private static void Prefix() => CustomRecords.Guard(CustomDialogue.Clear);
}
