using System.Globalization;
using HarmonyLib;
using Il2Cpp;
using Il2CppAssets.Scripts.Database;
using Il2CppAssets.Scripts.PeroTools.Commons;
using Il2CppAssets.Scripts.PeroTools.Managers;
using Il2CppAssets.Scripts.UI.Tips;

namespace CustomAlbums.Android;

internal static class HiddenSupport
{
    internal static readonly HashSet<string> LoadedHiddens = new(StringComparer.Ordinal);

    internal static int ResolveTriggerDifficulty(AlbumRecord album)
    {
        if (int.TryParse(album.Metadata.HiddenDifficulty, NumberStyles.Integer, CultureInfo.InvariantCulture, out var declared)
            && declared is >= 1 and <= 3 && album.Charts.ContainsKey(declared))
            return declared;
        if (album.Charts.ContainsKey(3)) return 3;
        if (album.Charts.ContainsKey(2)) return 2;
        if (album.Charts.ContainsKey(1)) return 1;
        return -1;
    }

    internal static int ResolveInvokeType(string mode) => mode?.Trim().ToUpperInvariant() switch
    {
        "PRESS" => 1,
        "TOGGLE" => 2,
        "CLICK" => 3,
        _ => 3
    };

    internal static void RegisterHiddenEntries(SpecialSongManager instance)
    {
        if (instance == null || !Mod.Ready) return;
        var hideInfos = instance.m_HideBmsInfos;
        var mapping = instance.m_ConfigHideMusic?.m_HideMusicObjectMapping;
        if (hideInfos == null || mapping == null) return;

        var added = 0;
        foreach (var album in AlbumCatalog.Albums)
        {
            if (!album.Charts.ContainsKey(4))
                continue;
            var uid = album.Uid;
            LoadedHiddens.Add(uid);
            var triggerDiff = ResolveTriggerDifficulty(album);
            if (!hideInfos.ContainsKey(uid))
            {
                var info = new SpecialSongManager.HideBmsInfo(
                    uid,
                    triggerDiff,
                    4,
                    album.AssetPrefix + "_map4",
                    null);
                hideInfos.Add(uid, info);
                added++;
            }

            var hideMusic = new HideMusicInfo
            {
                musicUid = uid,
                invokeType = ResolveInvokeType(album.Metadata.HiddenMode)
            };
            mapping[uid] = hideMusic;
        }

        if (added > 0)
            Mod.Log?.Msg("CA_HIDDEN_REGISTERED count=" + added);
    }

    internal static void ActivateHidden(SpecialSongManager.HideBmsInfo hideBms)
    {
        var musicInfo = GlobalDataBase.dbMusicTag?.GetMusicInfoFromAll(hideBms.uid);
        if (musicInfo == null) return;

        var triggerDiff = hideBms.triggerDiff;
        if (triggerDiff == -1)
        {
            musicInfo.AddMaskValue("difficulty1", (Il2CppSystem.Object)(Il2CppSystem.String)"0");
            musicInfo.AddMaskValue("difficulty3", (Il2CppSystem.Object)(Il2CppSystem.String)"0");
            triggerDiff = 2;
        }

        var diffKey = "difficulty" + triggerDiff;
        var designerKey = "levelDesigner" + triggerDiff;
        var hideDiff = hideBms.m_HideDiff;
        var diffValue = hideDiff switch
        {
            1 => musicInfo.difficulty1,
            2 => musicInfo.difficulty2,
            3 => musicInfo.difficulty3,
            4 => musicInfo.difficulty4,
            5 => musicInfo.difficulty5,
            _ => "?"
        };
        var designerValue = hideDiff switch
        {
            1 => musicInfo.levelDesigner1,
            2 => musicInfo.levelDesigner2,
            3 => musicInfo.levelDesigner3,
            4 => musicInfo.levelDesigner4,
            5 => musicInfo.levelDesigner5,
            _ => musicInfo.levelDesigner
        };
        if (string.IsNullOrEmpty(diffValue)) diffValue = "?";
        if (string.IsNullOrEmpty(designerValue)) designerValue = musicInfo.levelDesigner ?? "";

        musicInfo.AddMaskValue(diffKey, (Il2CppSystem.Object)(Il2CppSystem.String)diffValue);
        musicInfo.AddMaskValue(designerKey, (Il2CppSystem.Object)(Il2CppSystem.String)designerValue);
        musicInfo.SetDifficulty(triggerDiff, hideDiff);
    }
}

[HarmonyPatch(typeof(SpecialSongManager), nameof(SpecialSongManager.InitHideBmsInfoDic))]
internal static class HideBmsInfoDicPatch
{
    private static void Postfix(SpecialSongManager __instance)
    {
        try { HiddenSupport.RegisterHiddenEntries(__instance); }
        catch (Exception ex) { Mod.Log?.Warning("CA_HIDDEN_INIT_FAILED " + ex.Message); }
    }
}

[HarmonyPatch(typeof(SpecialSongManager), nameof(SpecialSongManager.InvokeHideBms))]
internal static class InvokeHideBmsPatch
{
    private static bool Prefix(MusicInfo musicInfo, SpecialSongManager __instance)
    {
        try
        {
            if (musicInfo == null || !Mod.Ready || string.IsNullOrEmpty(musicInfo.uid) || !musicInfo.uid.StartsWith("999-", StringComparison.Ordinal))
                return true;
            if (!HiddenSupport.LoadedHiddens.Contains(musicInfo.uid) || !__instance.m_HideBmsInfos.ContainsKey(musicInfo.uid))
                return true;

            var hideBms = __instance.m_HideBmsInfos[musicInfo.uid];
            __instance.m_IsInvokeHideDic[hideBms.uid] = true;

            var album = AlbumCatalog.FindByUid(musicInfo.uid);
            HiddenSupport.ActivateHidden(hideBms);

            var message = album?.Metadata.HiddenMessage;
            if (!string.IsNullOrWhiteSpace(message))
                PnlTipsManager.instance?.GetMessageBox("PnlSpecialsBmsAsk")?.Show("TIPS", message);

            SpecialSongManager.onTriggerHideBmsEvent?.Invoke();

            if (string.Equals(album?.Metadata.HiddenMode, "PRESS", StringComparison.OrdinalIgnoreCase))
                Singleton<EventManager>.instance?.Invoke("UI/OnSpecialsMusic", null);

            Mod.Log?.Msg("CA_HIDDEN_ACTIVATED uid=" + musicInfo.uid);
            return false;
        }
        catch (Exception ex)
        {
            Mod.Log?.Warning("CA_HIDDEN_INVOKE_FAILED " + ex.Message);
            return true;
        }
    }
}
