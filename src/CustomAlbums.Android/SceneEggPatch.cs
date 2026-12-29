using HarmonyLib;
using Il2CppAssets.Scripts.Common.SceneEgg;
using Il2CppAssets.Scripts.Database;
using Il2CppAssets.Scripts.TouhouLogic;
using Il2CppPeroPeroGames.GlobalDefines;

namespace CustomAlbums.Android;

internal enum SceneEggType
{
    None = -1,
    Cytus = 0,
    Wacca = 1,
    Queen = 2,
    Touhou = 3,
    Arknights = 4,
    Miku = 5,
    RinLen = 6,
    BlueArchive = 7,
    BadApple = 129,
    Christmas = 999
}

internal static class SceneEggSupport
{
    internal static SceneEggType Parse(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return SceneEggType.None;
        if (Enum.TryParse<SceneEggType>(value.Trim(), ignoreCase: true, out var parsed))
            return parsed;
        return SceneEggType.None;
    }

    internal static bool TryGetCurrent(out AlbumRecord album, out SceneEggType egg)
    {
        album = null;
        egg = SceneEggType.None;
        if (!Mod.Ready || AlbumCatalog.Albums.Count == 0)
            return false;
        var uid = DataHelper.selectedMusicUid;
        if (string.IsNullOrEmpty(uid) || !uid.StartsWith("999-", StringComparison.Ordinal))
            return false;
        album = AlbumCatalog.FindByUid(uid);
        if (album == null)
            return false;
        egg = Parse(album.Metadata.SceneEgg);
        return true;
    }
}

[HarmonyPatch(typeof(SceneEggAbstractController), nameof(SceneEggAbstractController.SceneEggHandle))]
internal static class SceneEggControllerPatch
{
    private static void Prefix(Il2CppSystem.Collections.Generic.List<int> sceneEggIdsBuffer)
    {
        try
        {
            if (sceneEggIdsBuffer == null || !SceneEggSupport.TryGetCurrent(out _, out var egg))
                return;
            if (egg is SceneEggType.None or SceneEggType.BadApple or SceneEggType.Christmas)
                return;
            var id = (int)egg;
            if (!sceneEggIdsBuffer.Contains(id))
                sceneEggIdsBuffer.Add(id);
            for (var i = sceneEggIdsBuffer.Count - 1; i >= 0; i--)
                if (sceneEggIdsBuffer[i] != id)
                    sceneEggIdsBuffer.RemoveAt(i);
            Mod.Log?.Msg("CA_SCENE_EGG_APPLIED egg=" + egg);
        }
        catch (Exception ex)
        {
            Mod.Log?.Warning("CA_SCENE_EGG_FAILED " + ex.Message);
        }
    }
}

[HarmonyPatch(typeof(DBTouhou), nameof(DBTouhou.AwakeInit))]
internal static class BadAppleEggPatch
{
    private static void Postfix()
    {
        try
        {
            if (!SceneEggSupport.TryGetCurrent(out _, out var egg) || egg != SceneEggType.BadApple)
                return;
            GlobalDataBase.dbTouhou.isBadApple = true;
            GlobalDataBase.s_DbOther.m_HpFx = TouhouLogic.ReplaceBadAppleString("fx_hp_ground");
            GlobalDataBase.s_DbOther.m_MusicFx = TouhouLogic.ReplaceBadAppleString("fx_score_ground");
            GlobalDataBase.s_DbOther.m_DustFx = TouhouLogic.ReplaceBadAppleString("dust_fx");
            Mod.Log?.Msg("CA_SCENE_EGG_BAD_APPLE_APPLIED");
        }
        catch (Exception ex)
        {
            Mod.Log?.Warning("CA_BAD_APPLE_FAILED " + ex.Message);
        }
    }
}

[HarmonyPatch(typeof(DBMusicTagDefine), nameof(DBMusicTagDefine.IsRinLenEggSong))]
internal static class RinLenEggPatch
{
    private static void Postfix(string uid, ref bool __result)
    {
        try
        {
            if (__result || !Mod.Ready || string.IsNullOrEmpty(uid) || !uid.StartsWith("999-", StringComparison.Ordinal))
                return;
            var album = AlbumCatalog.FindByUid(uid);
            if (album != null && SceneEggSupport.Parse(album.Metadata.SceneEgg) == SceneEggType.RinLen)
                __result = true;
        }
        catch (Exception ex)
        {
            Mod.Log?.Warning("CA_RINLEN_EGG_FAILED " + ex.Message);
        }
    }
}
