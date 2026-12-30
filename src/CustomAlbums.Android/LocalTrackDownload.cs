using HarmonyLib;
using Il2CppAssets.Scripts.Database;
using Il2CppHelper;
using Il2CppHotfixSystem.Bridge;
using Il2CppHotfixSystem.Core;
using Il2CppHotfixSystem.Resolver;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using System.Collections;
using MelonLoader;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.ResourceLocations;

namespace CustomAlbums.Android;

[HarmonyPatch(typeof(HotfixOrchestrator), nameof(HotfixOrchestrator.StartSingleTrackDownloadAsync))]
internal static class LocalTrackDownload
{
    private sealed class DecodeJob(AlbumRecord album)
    {
        internal readonly AlbumRecord Album = album;
        internal readonly CancellationTokenSource Cancellation = new();
        internal Task<AudioAssets.DecodedAudio> Task;
        internal bool Requested;
    }

    private static readonly SemaphoreSlim decoder = new(1);
    private static DecodeJob current;

    internal static Task<AudioAssets.DecodedAudio> Decode(AlbumRecord album, bool requested = true)
    {
        if (current?.Album == album && !current.Task.IsFaulted && !current.Task.IsCanceled)
        {
            current.Requested |= requested;
            return current.Task;
        }

        CancelPreload();
        var job = new DecodeJob(album) { Requested = requested };
        var token = job.Cancellation.Token;
        job.Task = Task.Run(async () =>
        {
            await decoder.WaitAsync(token).ConfigureAwait(false);
            try { return AudioAssets.Decode(album, false, token); }
            finally { decoder.Release(); }
        });
        _ = job.Task.ContinueWith(task =>
        {
            _ = task.Exception;
            lock (job) job.Cancellation.Dispose();
        }, TaskScheduler.Default);
        current = job;
        return job.Task;
    }

    internal static void CancelPreload(Task<AudioAssets.DecodedAudio> task = null)
    {
        var job = current;
        if (job == null || job.Requested || (task != null && job.Task != task)) return;
        current = null;
        try { lock (job) job.Cancellation.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    internal static void Release(Task<AudioAssets.DecodedAudio> task)
    {
        if (current?.Task == task) current = null;
    }

    private static bool Prefix(MusicInfo musicInfo, Il2CppSystem.Action onComplete, ref Il2CppSystem.Threading.Tasks.Task __result)
    {
        var album = CustomContentAvailability.Match(musicInfo);
        if (album == null)
            return true;
        try
        {
            album.CheckUnchanged();
            if (ResourceHook.HasMusic(album))
            {
                ResourceHook.PrepareLocalPlayback(album);
                __result = Il2CppSystem.Threading.Tasks.Task.CompletedTask;
                onComplete?.Invoke();
            }
            else
            {
                var completion = new Il2CppSystem.Threading.Tasks.TaskCompletionSource<Il2CppSystem.Object>();
                __result = completion.Task;
                var decoded = Decode(album);
                MelonCoroutines.Start(DecodeAndPublish(album, decoded, completion, onComplete));
            }
        }
        catch (Exception ex)
        {
            Mod.Log.Error("CA_LOCAL_TRACK_PREPARATION_FAILED uid=" + album.Uid + " " + ex);
            var error = new Il2CppSystem.IO.IOException("Local custom track validation or audio decoding failed: " + ex.Message);
            __result = Il2CppSystem.Threading.Tasks.Task.FromException(error);
        }

        return false;
    }

    private static IEnumerator DecodeAndPublish(AlbumRecord album, System.Threading.Tasks.Task<AudioAssets.DecodedAudio> decoded,
        Il2CppSystem.Threading.Tasks.TaskCompletionSource<Il2CppSystem.Object> completion, Il2CppSystem.Action onComplete)
    {
        // Decode on the worker; create Unity objects on the main thread.
        while (!decoded.IsCompleted) yield return null;
        try
        {
            ResourceHook.CompletePlayback(album, decoded.GetAwaiter().GetResult());
            onComplete?.Invoke();
            completion.SetResult(null);
        }
        catch (Exception ex)
        {
            Mod.Log.Error("CA_LOCAL_TRACK_PREPARATION_FAILED uid=" + album.Uid + " " + ex);
            completion.TrySetException(new Il2CppSystem.IO.IOException("Custom song preparation failed: " + ex.Message));
        }
        finally { Release(decoded); }
    }
    internal static IEnumerator DecodeAndInvoke(AlbumRecord album, System.Threading.Tasks.Task<AudioAssets.DecodedAudio> decoded, Il2CppSystem.Action onComplete)
    {
        while (!decoded.IsCompleted) yield return null;
        try
        {
            ResourceHook.CompletePlayback(album, decoded.GetAwaiter().GetResult());
            onComplete?.Invoke();
        }
        catch (Exception ex)
        {
            Mod.Log.Error("CA_LOCAL_TRACK_PREPARATION_FAILED uid=" + album.Uid + " " + ex);
        }
        finally { Release(decoded); }
    }
}

[HarmonyPatch(typeof(HotfixBridgeManager), nameof(HotfixBridgeManager.StartSingleTrackDownloadAsync))]
internal static class LocalTrackBridgeDownload
{
    private static bool Prefix(MusicInfo musicInfo, Il2CppSystem.Action onComplete)
    {
        var album = CustomContentAvailability.Match(musicInfo);
        if (album == null)
            return true;
        try
        {
            album.CheckUnchanged();
            if (ResourceHook.HasMusic(album))
            {
                ResourceHook.PrepareLocalPlayback(album);
                onComplete?.Invoke();
            }
            else
            {
                var decoded = LocalTrackDownload.Decode(album, requested: true);
                MelonCoroutines.Start(LocalTrackDownload.DecodeAndInvoke(album, decoded, onComplete));
            }
        }
        catch (Exception ex)
        {
            Mod.Log.Error("CA_LOCAL_TRACK_PREPARATION_FAILED uid=" + album.Uid + " " + ex);
        }

        return false;
    }
}

[HarmonyPatch(typeof(Il2Cpp.PnlPreparation), nameof(Il2Cpp.PnlPreparation.OnEnable))]
internal static class CustomAudioPreload
{
    private static void Postfix()
    {
        var album = CustomContentAvailability.Match(GlobalDataBase.dbMusicTag?.CurMusicInfo());
        if (album != null && !ResourceHook.HasMusic(album)) LocalTrackDownload.Decode(album, requested: false);
        else LocalTrackDownload.CancelPreload();
    }
}

[HarmonyPatch(typeof(Il2Cpp.PnlPreparation), nameof(Il2Cpp.PnlPreparation.OnBattleStart))]
internal static class CustomAudioStart
{
    private static object waiting;
    private static Il2Cpp.PnlPreparation waitingPanel;
    private static AlbumRecord waitingAlbum;

    private static bool Prefix(Il2Cpp.PnlPreparation __instance)
    {
        var album = CustomContentAvailability.Match(GlobalDataBase.dbMusicTag?.CurMusicInfo());
        if (album == null || ResourceHook.HasMusic(album)) return true;
        if (waiting != null && waitingPanel == __instance && waitingAlbum == album) return false;
        var attempt = new object();
        waiting = attempt;
        waitingPanel = __instance;
        waitingAlbum = album;
        MelonCoroutines.Start(WaitForAudio(__instance, album, LocalTrackDownload.Decode(album, requested: true), attempt));
        return false;
    }

    private static IEnumerator WaitForAudio(Il2Cpp.PnlPreparation panel, AlbumRecord album,
        System.Threading.Tasks.Task<AudioAssets.DecodedAudio> decoded, object attempt)
    {
        var stillCurrent = false;
        try
        {
            while (ReferenceEquals(waiting, attempt) && panel != null && panel.isActiveAndEnabled &&
                GlobalDataBase.dbMusicTag?.CurMusicInfo()?.uid == album.Uid && !decoded.IsCompleted) yield return null;
            stillCurrent = ReferenceEquals(waiting, attempt);
        }
        finally
        {
            if (ReferenceEquals(waiting, attempt))
            {
                waiting = null;
                waitingPanel = null;
                waitingAlbum = null;
            }
        }
        if (!stillCurrent) yield break;
        if (panel == null || !panel.isActiveAndEnabled || GlobalDataBase.dbMusicTag?.CurMusicInfo()?.uid != album.Uid || !decoded.IsCompleted)
        {
            LocalTrackDownload.CancelPreload(decoded);
            yield break;
        }
        try
        {
            ResourceHook.CompletePlayback(album, decoded.GetAwaiter().GetResult());
            panel.OnBattleStart();
        }
        catch (Exception ex)
        {
            Mod.Log.Error("CA_LOCAL_TRACK_PREPARATION_FAILED uid=" + album.Uid + " " + ex);
        }
        finally { LocalTrackDownload.Release(decoded); }
    }
}

internal static class HotfixKeyFilter
{
    private static Il2CppSystem.Type objectType;

    internal static bool IsSyntheticAlbum(int albumJsonIndex)
        => albumJsonIndex == AlbumCatalog.AlbumJsonIndex;

    internal static bool IsSyntheticMusic(MusicInfo musicInfo)
        => musicInfo != null
           && (musicInfo.albumJsonIndex == AlbumCatalog.AlbumJsonIndex
               || CustomContentAvailability.Match(musicInfo) != null);

    internal static Il2CppStringArray Empty() => new(0);

    internal static Il2CppStringArray Sanitize(Il2CppStringArray keys, int albumJsonIndex)
    {
        if (keys == null || keys.Length == 0)
            return keys;

        var locators = CollectLocators();
        List<string> kept = null;
        var removed = 0;

        for (var i = 0; i < keys.Length; i++)
        {
            var key = keys[i];
            var keep = !string.IsNullOrEmpty(key) && AlbumCatalog.FindAsset(key) == null;
            if (keep && locators != null && locators.Count > 0)
                keep = IsLocated(locators, key);

            if (keep)
            {
                kept?.Add(key);
            }
            else
            {
                if (kept == null)
                {
                    kept = new List<string>(keys.Length - 1);
                    for (var j = 0; j < i; j++)
                        kept.Add(keys[j]);
                }
                removed++;
            }
        }

        if (kept == null)
            return keys;

        Mod.Log?.Msg($"CA_HOTFIX_FILTERED_KEYS album={albumJsonIndex} removed={removed} kept={kept.Count}");
        if (kept.Count == 0)
            return Empty();

        var filtered = new Il2CppStringArray(kept.Count);
        for (var i = 0; i < kept.Count; i++)
            filtered[i] = kept[i];
        return filtered;
    }

    private static List<IResourceLocator> CollectLocators()
    {
        try
        {
            var raw = Addressables.ResourceLocators;
            if (raw == null)
                return null;
            var enumerable = raw.TryCast<Il2CppSystem.Collections.IEnumerable>();
            if (enumerable == null)
                return null;
            var enumerator = enumerable.GetEnumerator();
            if (enumerator == null)
                return null;
            try
            {
                var list = new List<IResourceLocator>(4);
                while (enumerator.MoveNext())
                {
                    var locator = enumerator.Current?.TryCast<IResourceLocator>();
                    if (locator != null)
                        list.Add(locator);
                }
                return list.Count > 0 ? list : null;
            }
            finally
            {
                enumerator.TryCast<Il2CppSystem.IDisposable>()?.Dispose();
            }
        }
        catch (Exception ex)
        {
            Mod.Log?.Warning("CA_HOTFIX_LOCATOR_ENUM_FAILED " + ex.Message);
            return null;
        }
    }

    private static bool IsLocated(List<IResourceLocator> locators, string key)
    {
        try
        {
            var type = objectType ??= Il2CppType.Of<Il2CppSystem.Object>();
            var boxedKey = (Il2CppSystem.Object)(Il2CppSystem.String)key;
            for (var i = 0; i < locators.Count; i++)
            {
                if (locators[i].Locate(boxedKey, type, out var locations) && locations != null)
                    return true;
            }
            return false;
        }
        catch
        {
            // Fail open on unexpected IL2CPP interop errors so official keys are never wrongly dropped.
            return true;
        }
    }
}

[HarmonyPatch(typeof(AssetKeyResolver), nameof(AssetKeyResolver.GetAssetKeysForAlbum))]
internal static class SyntheticAlbumAssetKeysPatch
{
    private static bool Prefix(int albumJsonIndex, ref Il2CppStringArray __result)
    {
        if (!HotfixKeyFilter.IsSyntheticAlbum(albumJsonIndex))
            return true;
        __result = HotfixKeyFilter.Empty();
        return false;
    }

    private static void Postfix(int albumJsonIndex, ref Il2CppStringArray __result)
    {
        if (HotfixKeyFilter.IsSyntheticAlbum(albumJsonIndex))
            return;
        __result = HotfixKeyFilter.Sanitize(__result, albumJsonIndex);
    }
}

[HarmonyPatch(typeof(AssetKeyResolver), nameof(AssetKeyResolver.GetAssetKeysForMusic))]
internal static class SyntheticMusicAssetKeysPatch
{
    private static bool Prefix(MusicInfo musicInfo, ref Il2CppStringArray __result)
    {
        if (!HotfixKeyFilter.IsSyntheticMusic(musicInfo))
            return true;
        __result = HotfixKeyFilter.Empty();
        return false;
    }
}

[HarmonyPatch(typeof(HotFixHelper), nameof(HotFixHelper.GetMusicAssetByAlbumJsonIndex))]
internal static class LegacyHotFixAlbumAssetKeysPatch
{
    private static bool Prefix(int jsonIndex, ref Il2CppStringArray __result)
    {
        if (!HotfixKeyFilter.IsSyntheticAlbum(jsonIndex))
            return true;
        __result = HotfixKeyFilter.Empty();
        return false;
    }
}

[HarmonyPatch(typeof(HotFixHelper), nameof(HotFixHelper.GetMusicAssetKeyByMusicInfo))]
internal static class LegacyHotFixMusicAssetKeysPatch
{
    private static bool Prefix(MusicInfo musicInfo, ref Il2CppStringArray __result)
    {
        if (!HotfixKeyFilter.IsSyntheticMusic(musicInfo))
            return true;
        __result = HotfixKeyFilter.Empty();
        return false;
    }
}
