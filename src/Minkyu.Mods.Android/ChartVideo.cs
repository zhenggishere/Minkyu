using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CustomAlbums.Core;
using HarmonyLib;
using Il2Cpp;
using Il2CppAssets.Scripts.Database;
using Il2CppAssets.Scripts.GameCore.Managers;
using Il2CppAssets.Scripts.UI.Panels;
using Il2CppFormulaBase;
using Il2CppGameLogic;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Minkyu.Mods;

internal static class ChartVideo
{
    private static readonly object extractionGate = new();
    private static CancellationTokenSource preparationCancellation;
    private static NativeVideo player;
    private static Camera videoCamera;
    private static RawImage rawImage;
    private static readonly List<(Camera Camera, CameraClearFlags ClearFlags, int CullingMask)> modifiedCameras = new();
    private static float opacity;
    private static bool videoEnabled = true;
    private static bool sceneReady, stageStarted, sawZeroClock, playRequested;
    private static bool visible, paused, reportedReady;
    private static float preparingAt, nextCorrection, nextSeekAllowed, nextSpeedChangeAllowed, nextSyncLog;
    private static double lastVideoTime = -1;
    private static double pausedMusicTime = -1;
    private static float currentSpeed = 1f;
    private static int seekCount;
    private static bool seekDisabled;
    private static Task<(string File, CinemaSettings Settings)> preparing;
    private static readonly Dictionary<int, (Renderer Renderer, bool Enabled)> scenery = new();

    private static bool IsVideoAllowed() => Mod.On("Media.Video") && !Mod.On("Performance.LowSpec");

    internal static void RefreshSettings()
    {
        videoEnabled = IsVideoAllowed();
        if (!videoEnabled && (player != null || preparing != null))
            Stop();
    }

    internal static void Prepare()
    {
        Stop();
        videoEnabled = IsVideoAllowed();
        if (!videoEnabled) return;
        var stage = GlobalDataBase.dbBattleStage;
        var uid = stage.musicUid;
        var difficulty = stage.selectedDifficulty;
        if (CustomAlbums.Android.Mod.GetAlbumPath(uid) == null) return;
        var cache = Path.Combine(Application.temporaryCachePath, "MinkyuVideo");
        var cancellation = new CancellationTokenSource();
        preparationCancellation = cancellation;
        var token = cancellation.Token;
        preparing = Task.Run(() =>
        {
            try
            {
                lock (extractionGate)
                {
                    token.ThrowIfCancellationRequested();
                    return CustomAlbums.Android.Mod.ReadAlbum(uid, archive =>
                    {
                        var cinema = CinemaSettings.Read(archive);
                        if (cinema == null || !cinema.Difficulties.Contains(difficulty)) return default;
                        var file = Extract(archive, cinema, cache, token);
                        return (file, cinema);
                    });
                }
            }
            catch (OperationCanceledException) { return default; }
            catch (Exception ex)
            {
                Mod.Log.Warning("Custom video preparation failed: " + ex.Message);
                return default;
            }
        });
    }

    private static string Extract(MdmArchive archive, CinemaSettings cinema, string cache, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(cache);
        // Include a short hash of cinema.FileName so charts with per-difficulty videos never collide.
        var nameHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cinema.FileName.ToLowerInvariant())))[..8];
        var file = Path.Combine(cache, $"{archive.Id}_{nameHash}.mp4");
        if (!File.Exists(file))
        {
            // Only one worker may extract or prune the cache at a time.
            var pending = file + ".pending";
            try
            {
                if (File.Exists(pending)) File.Delete(pending);
                archive.ExtractAsset(cinema.FileName, pending, token);
                token.ThrowIfCancellationRequested();
                File.Move(pending, file, true);
                foreach (var old in Directory.EnumerateFiles(cache, "*.mp4"))
                {
                    token.ThrowIfCancellationRequested();
                    if (!string.Equals(old, file, StringComparison.Ordinal)) File.Delete(old);
                }
            }
            finally
            {
                if (File.Exists(pending)) File.Delete(pending);
            }
        }
        token.ThrowIfCancellationRequested();
        return file;
    }

    private static Camera FindBaseCamera()
    {
        var cameras = Camera.allCameras;
        if (cameras == null) return null;
        return cameras.FirstOrDefault(c => c != null && c.name == "Camera_2D")
            ?? cameras.FirstOrDefault(c => c != null && c.name == "Camera_3D")
            ?? Camera.main;
    }

    private static void CreatePlayer(string file, CinemaSettings cinema, Camera baseCamera)
    {
        opacity = cinema.Opacity;
        var cameraObject = new GameObject("Minkyu.Cinema");
        videoCamera = cameraObject.AddComponent<Camera>();
        videoCamera.CopyFrom(baseCamera);
        cameraObject.transform.position = baseCamera.transform.position;
        cameraObject.transform.rotation = baseCamera.transform.rotation;
        videoCamera.depth = Camera.allCameras.Where(c => c != null && c != videoCamera).Min(c => c.depth) - 1;
        videoCamera.cullingMask = 1 << 31;
        videoCamera.clearFlags = CameraClearFlags.SolidColor;
        videoCamera.backgroundColor = Color.black;
        videoCamera.enabled = true;
        ConfigureOverlayCameras();
        HideScenery();
        player = new NativeVideo(cameraObject);
        player.Configure(file, videoCamera, cinema.Opacity);
        preparingAt = Time.realtimeSinceStartup;
        player.Prepare();
        Mod.Log.Msg("Custom video preparing");
    }

    private static void ConfigureOverlayCameras()
    {
        if (modifiedCameras.Count > 0) return;
        var cameras = Camera.allCameras;
        if (cameras == null) return;
        var summary = new List<string>();
        foreach (var cam in cameras)
        {
            if (cam == null || cam == videoCamera) continue;
            summary.Add($"{cam.name}(d={cam.depth},cf={cam.clearFlags},rt={(cam.targetTexture != null ? 1 : 0)})");
            if (cam.targetTexture != null) continue;
            var needsClearOverride = cam.clearFlags == CameraClearFlags.SolidColor || cam.clearFlags == CameraClearFlags.Skybox;
            var hasVideoLayer = (cam.cullingMask & (1 << 31)) != 0;
            if (!needsClearOverride && !hasVideoLayer) continue;
            modifiedCameras.Add((cam, cam.clearFlags, cam.cullingMask));
            if (needsClearOverride) cam.clearFlags = CameraClearFlags.Depth;
            if (hasVideoLayer) cam.cullingMask &= ~(1 << 31);
        }
        Mod.Log.Msg("Custom video cameras: " + string.Join(", ", summary));
    }

    // Runs when PnlBattle enters the scene (during character run-in, ~3-4s before music starts).
    // Preparing here warms up MediaCodec so the video is ready to start on frame 0 with zero delay.
    internal static void SceneReady()
    {
        if (preparing == null && player == null) Prepare();
        sceneReady = true;
        paused = false;
        nextCorrection = 0;
    }

    // Runs when StageBattleComponent.GameStart begins the music clock (matching PC Cinema's GameStartPatch).
    internal static void MusicStart()
    {
        if (preparing == null && player == null) Prepare();
        sceneReady = true;
        stageStarted = true;
        paused = false;
        nextCorrection = 0;
        if (Mod.DiagnosticLogging)
        {
            var stage = StageBattleComponent.instance;
            var musicTime = stage != null ? (double)stage.timeFromMusicStart : 0.0;
            Mod.Log.Msg(string.Create(CultureInfo.InvariantCulture, $"Custom video stage start: music={musicTime:F3}s prepared={player?.isPrepared == true}"));
        }
    }

    internal static void PauseImmediate()
    {
        if (player == null || !playRequested || paused) return;
        var stage = StageBattleComponent.instance;
        if (stage == null || !stage.isPause) return;
        pausedMusicTime = (double)stage.timeFromMusicStart;
        player.Pause();
        paused = true;
    }

    internal static void Tick()
    {
        if (player == null && preparing == null) return;
        try { UpdatePlayer(); }
        catch
        {
            Stop();
            throw;
        }
    }

    private static void UpdatePlayer()
    {
        // Wait for the battle scene (PnlBattle.GameStart) before attaching to its camera so a scene transition cannot destroy it.
        if (sceneReady && preparing != null && preparing.IsCompleted)
        {
            var baseCamera = FindBaseCamera();
            if (baseCamera != null)
            {
                var done = preparing;
                preparing = null;
                if (done.IsFaulted || done.IsCanceled)
                {
                    if (done.IsFaulted) Mod.Log.Warning("Custom video preparation failed: " + done.Exception?.GetBaseException().Message);
                    return;
                }
                var result = done.Result;
                if (result.File != null && videoEnabled) CreatePlayer(result.File, result.Settings, baseCamera);
            }
        }
        if (player == null || videoCamera == null) return;
        if (!videoEnabled) { Stop(); return; }
        if (!player.isPrepared)
        {
            if (Time.realtimeSinceStartup - preparingAt > 20)
            {
                Mod.Log.Warning("Custom video preparation timed out");
                Stop();
            }
            return;
        }
        if (!reportedReady)
        {
            reportedReady = true;
            Mod.Log.Msg(string.Create(CultureInfo.InvariantCulture,
                $"Custom video ready: {player.width}x{player.height} canSeek={player.canSetTime} canSpeed={player.canSetPlaybackSpeed} len={player.length:F2}s"));
        }
        var stage = StageBattleComponent.instance;
        if (!sceneReady || stage == null) return;

        var musicTime = (double)stage.timeFromMusicStart;
        if (!double.IsFinite(musicTime)) return;

        if (!playRequested)
        {
            if (stage.isPause) return;
            // During the intro / countdown / negative audio offset, timeFromMusicStart is 0 or negative.
            // Wait until the music clock actually advances past 0 so video never launches early during the run-in.
            if (musicTime <= 0.001)
            {
                sawZeroClock = true;
                return;
            }
            if (!stageStarted && !(sawZeroClock && stage.isInGame))
                return;

            playRequested = true;
            var videoLength = player.length;
            if (musicTime >= 0.4 && player.canSetTime && (!double.IsFinite(videoLength) || musicTime < videoLength - 0.5))
            {
                player.time = musicTime;
                seekCount++;
            }
            player.Play();
            currentSpeed = 1f;
            lastVideoTime = -1;
            nextCorrection = Time.unscaledTime + 0.35f;
            nextSeekAllowed = Time.unscaledTime + 6.0f;
            nextSpeedChangeAllowed = Time.unscaledTime + 0.75f;
            nextSyncLog = Time.unscaledTime + 2.0f;
            if (Mod.DiagnosticLogging)
                Mod.Log.Msg(string.Create(CultureInfo.InvariantCulture, $"Custom video started at music={musicTime:F3}s stageStarted={stageStarted}"));
        }

        if (!visible)
        {
            var currentTex = player.Texture;
            if (currentTex != null)
            {
                // Video composition shaders are stripped; draw the texture with the UI shader.
                var canvasObject = new GameObject("Minkyu.VideoCanvas", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>(), Il2CppInterop.Runtime.Il2CppType.Of<Canvas>());
                canvasObject.layer = 31;
                canvasObject.transform.SetParent(videoCamera.transform, false);
                var canvas = canvasObject.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = videoCamera;
                canvas.planeDistance = Math.Max(1, videoCamera.nearClipPlane + 1);
                var imageObject = new GameObject("Video", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>(), Il2CppInterop.Runtime.Il2CppType.Of<CanvasRenderer>(), Il2CppInterop.Runtime.Il2CppType.Of<RawImage>());
                imageObject.layer = 31;
                imageObject.transform.SetParent(canvasObject.transform, false);
                var image = imageObject.GetComponent<RawImage>();
                image.raycastTarget = false;
                image.texture = currentTex;
                image.color = new Color(1, 1, 1, opacity);
                image.rectTransform.anchorMin = Vector2.zero;
                image.rectTransform.anchorMax = Vector2.one;
                image.rectTransform.offsetMin = image.rectTransform.offsetMax = Vector2.zero;
                var ratio = (float)player.width / player.height / videoCamera.aspect;
                if (!float.IsFinite(ratio) || ratio <= 0) ratio = 1;
                image.uvRect = ratio < 1 ? new Rect(0, (1 - ratio) / 2, 1, ratio) : new Rect((1 - 1 / ratio) / 2, 0, 1 / ratio, 1);
                rawImage = image;
                visible = true;
                videoCamera.enabled = true;
                ConfigureOverlayCameras();
                HideScenery();
                Mod.Log.Msg("Custom video texture visible");
            }
        }

        if (stage.isPause)
        {
            if (!paused)
            {
                pausedMusicTime = musicTime;
                player.Pause();
                paused = true;
            }
            return;
        }
        if (paused)
        {
            // Keep video paused during any post-unpause countdown until the music clock actually resumes moving.
            if (pausedMusicTime >= 0 && Math.Abs(musicTime - pausedMusicTime) < 0.001)
                return;
            paused = false;
            pausedMusicTime = -1;
            // Resume directly from paused frame without flushing MediaCodec via seekTo.
            player.Play();
            lastVideoTime = -1;
            nextCorrection = Time.unscaledTime + 0.35f;
            nextSeekAllowed = Time.unscaledTime + 4.0f;
            return;
        }

        if (!visible || Time.unscaledTime < nextCorrection || !player.isPlaying) return;
        nextCorrection = Time.unscaledTime + 0.20f;

        if (rawImage != null)
        {
            var currentTex = player.Texture;
            if (currentTex != null && rawImage.texture != currentTex)
                rawImage.texture = currentTex;
        }

        if (musicTime < 0) return;
        var length = player.length;
        if (double.IsFinite(length) && length > 0 && musicTime >= length - 0.25)
        {
            SetSpeed(1f);
            return;
        }

        var videoTime = player.time;
        if (!double.IsFinite(videoTime) || videoTime < 0) return;

        // Only evaluate drift once the decoder has actually advanced to a new timestamp.
        if (lastVideoTime >= 0 && Math.Abs(videoTime - lastVideoTime) < 0.001) return;
        lastVideoTime = videoTime;

        var drift = videoTime - musicTime;
        if (Mod.DiagnosticLogging && Time.unscaledTime >= nextSyncLog)
        {
            nextSyncLog = Time.unscaledTime + 5.0f;
            Mod.Log.Msg(string.Create(CultureInfo.InvariantCulture,
                $"Custom video sync: video={videoTime:F2}s music={musicTime:F2}s drift={drift:F2}s frame={player.frame} speed={currentSpeed:F2}"));
        }

        // Emergency hard-seek only on massive drift, with strict cooldown & cap so Android MediaCodec can never enter a flush loop.
        if (Math.Abs(drift) > 2.5 && player.canSetTime && !seekDisabled && Time.unscaledTime >= nextSeekAllowed)
        {
            seekCount++;
            if (seekCount >= 3) seekDisabled = true;
            player.time = musicTime;
            SetSpeed(1f);
            lastVideoTime = -1;
            nextSeekAllowed = Time.unscaledTime + 8.0f;
            nextCorrection = Time.unscaledTime + 0.8f;
            Mod.Log.Msg(string.Create(CultureInfo.InvariantCulture,
                $"Custom video resync seek #{seekCount}: video={videoTime:F2}s -> music={musicTime:F2}s"));
            return;
        }

        if (!player.canSetPlaybackSpeed || Time.unscaledTime < nextSpeedChangeAllowed) return;
        float desiredSpeed = currentSpeed;
        if (drift < -1.2) desiredSpeed = 1.20f;
        else if (drift < -0.35) desiredSpeed = 1.10f;
        else if (drift < -0.08) desiredSpeed = 1.04f;
        else if (drift > 1.2) desiredSpeed = 0.80f;
        else if (drift > 0.35) desiredSpeed = 0.90f;
        else if (drift > 0.08) desiredSpeed = 0.96f;
        else if (Math.Abs(drift) < 0.035) desiredSpeed = 1.0f;
        SetSpeed(desiredSpeed);
    }

    private static void SetSpeed(float speed)
    {
        if (!player.canSetPlaybackSpeed || Math.Abs(speed - currentSpeed) < 0.01f) return;
        try
        {
            player.playbackSpeed = speed;
            currentSpeed = speed;
            nextSpeedChangeAllowed = Time.unscaledTime + 0.75f;
            if (Mod.DiagnosticLogging)
                Mod.Log.Msg(string.Create(CultureInfo.InvariantCulture, $"Custom video speed={speed:F2}"));
        }
        catch (Exception ex)
        {
            Mod.Log.Warning("Custom video speed failed: " + ex.Message);
            nextSpeedChangeAllowed = Time.unscaledTime + 60.0f;
        }
    }

    internal static void HideScenery()
    {
        if (videoCamera == null) return;
        var scene = GameGlobal.gGameMusicScene;
        if (scene?.scenes != null)
        {
            foreach (var root in scene.scenes) Hide(root);
        }
        else if (scene?.scene != null) Hide(scene.scene);
    }

    internal static void Fever(FeverEffectManager fever)
    {
        if (videoCamera != null && fever.m_Background != null) Hide(fever.m_Background);
    }

    private static void Hide(GameObject root)
    {
        if (root == null) return;
        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            scenery.TryAdd(renderer.GetInstanceID(), (renderer, renderer.enabled));
            renderer.enabled = false;
        }
    }

    internal static void Stop()
    {
        preparationCancellation?.Cancel();
        preparationCancellation?.Dispose();
        preparationCancellation = null;
        preparing = null;
        try { player?.Stop(); }
        catch (Exception ex) { Mod.Log.Warning("Custom video stop failed: " + ex.Message); }
        player = null;
        rawImage = null;
        foreach (var entry in modifiedCameras)
        {
            if (entry.Camera != null)
            {
                entry.Camera.clearFlags = entry.ClearFlags;
                entry.Camera.cullingMask = entry.CullingMask;
            }
        }
        modifiedCameras.Clear();
        if (videoCamera != null) Object.Destroy(videoCamera.gameObject);
        videoCamera = null;
        foreach (var state in scenery.Values) if (state.Renderer != null) state.Renderer.enabled = state.Enabled;
        scenery.Clear();
        sceneReady = stageStarted = sawZeroClock = visible = paused = reportedReady = playRequested = seekDisabled = false;
        lastVideoTime = -1;
        pausedMusicTime = -1;
        currentSpeed = 1f;
        seekCount = 0;
    }
}

[HarmonyPatch(typeof(StageBattleComponent), nameof(StageBattleComponent.Load))]
internal static class VideoLoad
{
    private static void Postfix() => Mod.Guard(() =>
    {
        try { ChartVideo.Prepare(); }
        catch { ChartVideo.Stop(); throw; }
    });
}

[HarmonyPatch(typeof(PnlBattle), nameof(PnlBattle.GameStart))]
internal static class VideoSceneReady
{
    private static void Postfix() => Mod.Guard(ChartVideo.SceneReady);
}

[HarmonyPatch(typeof(StageBattleComponent), nameof(StageBattleComponent.GameStart))]
internal static class VideoMusicStart
{
    private static void Postfix() => Mod.Guard(ChartVideo.MusicStart);
}

[HarmonyPatch(typeof(StageBattleComponent), nameof(StageBattleComponent.Pause))]
internal static class VideoPause
{
    private static void Postfix() => Mod.Guard(ChartVideo.PauseImmediate);
}

[HarmonyPatch(typeof(StageBattleComponent), nameof(StageBattleComponent.GameRestart))]
internal static class VideoRestart
{
    // Stop before the scene destroys the native player; recreate it at GameStart.
    private static void Prefix() => Mod.Guard(ChartVideo.Stop);
}

[HarmonyPatch(typeof(StageBattleComponent), nameof(StageBattleComponent.Exit))]
internal static class VideoExit
{
    private static void Prefix() => Mod.Guard(ChartVideo.Stop);
}

[HarmonyPatch(typeof(StatisticsManager), nameof(StatisticsManager.OnBattleEnd))]
internal static class VideoResult
{
    private static void Prefix() => Mod.Guard(ChartVideo.Stop);
}

[HarmonyPatch(typeof(SceneChangeController), nameof(SceneChangeController.OnControllerStart))]
internal static class VideoScene
{
    private static void Postfix() => Mod.Guard(ChartVideo.HideScenery);
}

[HarmonyPatch(typeof(FeverEffectManager), nameof(FeverEffectManager.ActivateFever))]
internal static class VideoFever
{
    private static void Postfix(FeverEffectManager __instance) => Mod.Guard(() => ChartVideo.Fever(__instance));
}
