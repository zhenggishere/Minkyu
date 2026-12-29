using HarmonyLib;
using Il2Cpp;
using Il2CppAssets.Scripts.Database;
using Il2CppAssets.Scripts.GameCore.HostComponent;
using Il2CppAssets.Scripts.GameCore.Managers;
using Il2CppAssets.Scripts.GameCore.GameObjectLogics.GameObjectManager;
using Il2CppAssets.Scripts.PeroTools.Managers;
using Il2CppAssets.Scripts.UI.Panels;
using Il2CppGameLogic;
using Il2CppAssets.Scripts.UI.GameMain;
using UnityEngine;
using UnityEngine.UI;

namespace Minkyu.Mods;

internal static class SelectiveEffects
{
    internal static bool InBattle;
    private static readonly Dictionary<int, (Renderer Renderer, bool Enabled)> renderers = new();
    private static readonly Dictionary<int, (Graphic Graphic, bool Enabled)> graphics = new();
    private static readonly Dictionary<int, (Graphic Graphic, Color Color)> colors = new();
    private static readonly Dictionary<int, (Transform Transform, Vector3 Original, Vector3 Applied)> scales = new();
    private static readonly Dictionary<int, (GameObject Object, bool Active)> objects = new();
    private static readonly Dictionary<int, (Il2CppSpine.Unity.SkeletonAnimation Animation, float Alpha)> enemyAlpha = new();
    private static bool snapshotHooked;
    private static bool enabled, lowSpecActive, all, judgement, perfect, great, pass, girlHit, hold, music, heart, boss, dust, hurt, elfin, stars, truePerfect;
    private static bool fever, feverBackground, feverStars, feverTransition, hit, hitAnimation;
    private static bool health, score, progress, pause, combo, background, floorOnly, hitPoints, girl, hideElfin;
    private static int judgementSize;
    private static bool qualityOverridden;
    private static int origAntiAliasing, origPixelLightCount;
    private static ShadowQuality origShadows;

    private static readonly Dictionary<string, byte> effectClassificationCache = new(StringComparer.Ordinal);
    private const byte EffectHide = 1;
    private const byte EffectStars = 2;
    private const byte EffectJudgement = 4;

    private static void ApplyLowSpecQuality(bool active)
    {
        try
        {
            if (active)
            {
                if (!qualityOverridden)
                {
                    origAntiAliasing = QualitySettings.antiAliasing;
                    origPixelLightCount = QualitySettings.pixelLightCount;
                    origShadows = QualitySettings.shadows;
                    qualityOverridden = true;
                }
                if (QualitySettings.antiAliasing != 0) QualitySettings.antiAliasing = 0;
                if (QualitySettings.pixelLightCount != 0) QualitySettings.pixelLightCount = 0;
                if (QualitySettings.shadows != ShadowQuality.Disable) QualitySettings.shadows = ShadowQuality.Disable;
            }
            else if (qualityOverridden)
            {
                QualitySettings.antiAliasing = origAntiAliasing;
                QualitySettings.pixelLightCount = origPixelLightCount;
                QualitySettings.shadows = origShadows;
                qualityOverridden = false;
            }
        }
        catch { }
    }

    private static void Snapshot()
    {
        if (Mod.Settings == null) return;
        effectClassificationCache.Clear();
        var user = Mod.On("Effects.Enabled");
        lowSpecActive = Mod.On("Performance.LowSpec");
        enabled = user || lowSpecActive;
        all = user && Mod.On("Effects.All");
        judgement = user && Mod.On("Effects.Judgement");
        perfect = user && Mod.On("Effects.Perfect");
        great = user && Mod.On("Effects.Great");
        pass = user && Mod.On("Effects.Pass");
        girlHit = (user && Mod.On("Effects.GirlHit")) || lowSpecActive;
        hold = (user && Mod.On("Effects.Hold")) || lowSpecActive;
        music = (user && Mod.On("Effects.Music")) || lowSpecActive;
        heart = (user && Mod.On("Effects.Heart")) || lowSpecActive;
        boss = (user && Mod.On("Effects.Boss")) || lowSpecActive;
        dust = (user && Mod.On("Effects.Dust")) || lowSpecActive;
        hurt = user && Mod.On("Effects.Hurt");
        elfin = (user && Mod.On("Effects.Elfin")) || lowSpecActive;
        stars = (user && Mod.On("Effects.Stars")) || lowSpecActive;
        truePerfect = user && Mod.On("Effects.TruePerfect");
        fever = user && Mod.On("Effects.Fever");
        feverBackground = (user && Mod.On("Effects.FeverBackground")) || lowSpecActive;
        feverStars = (user && Mod.On("Effects.FeverStars")) || lowSpecActive;
        feverTransition = (user && Mod.On("Effects.FeverTransition")) || lowSpecActive;
        hit = (user && Mod.On("Effects.Hit")) || lowSpecActive;
        hitAnimation = (user && Mod.On("Effects.HitAnimation")) || lowSpecActive;
        health = user && Mod.On("Effects.Health");
        score = user && Mod.On("Effects.Score");
        progress = user && Mod.On("Effects.Progress");
        pause = user && Mod.On("Effects.Pause");
        combo = user && Mod.On("Effects.Combo");
        background = user && Mod.On("Effects.Background");
        floorOnly = user && Mod.On("Effects.FloorOnly");
        hitPoints = user && Mod.On("Effects.HitPoints");
        girl = user && Mod.On("Effects.Girl");
        hideElfin = user && Mod.On("Effects.HideElfin");
        judgementSize = user ? Mod.Settings.Get<int>("Effects.JudgementSize") : 100;
        ApplyLowSpecQuality(InBattle && lowSpecActive);
        if (snapshotHooked) return;
        snapshotHooked = true;
        Mod.Settings.Changed += () => { if (InBattle) Snapshot(); else ApplyLowSpecQuality(false); };
    }

    private static readonly HashSet<int> hiddenRoots = new();

    internal static void HideVisuals(GameObject root)
    {
        if (root == null) return;
        hiddenRoots.Add(root.GetInstanceID());
        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            renderers.TryAdd(renderer.GetInstanceID(), (renderer, renderer.enabled));
            renderer.enabled = false;
        }
        foreach (var graphic in root.GetComponentsInChildren<Graphic>(true))
        {
            graphics.TryAdd(graphic.GetInstanceID(), (graphic, graphic.enabled));
            graphic.enabled = false;
        }
    }
    private static void HideUi(GameObject root)
    {
        if (root == null) return;
        objects.TryAdd(root.GetInstanceID(), (root, root.activeSelf));
        root.SetActive(false);
    }
    internal static void RestoreVisuals(GameObject root)
    {
        if (root == null || (renderers.Count == 0 && graphics.Count == 0)) return;
        if (!hiddenRoots.Remove(root.GetInstanceID())) return;
        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            if (renderers.Remove(renderer.GetInstanceID(), out var state)) renderer.enabled = state.Enabled;
        foreach (var graphic in root.GetComponentsInChildren<Graphic>(true))
            if (graphics.Remove(graphic.GetInstanceID(), out var state)) graphic.enabled = state.Enabled;
    }
    internal static void RestoreEnemy(BaseEnemyObjectController enemy)
    {
        RestoreVisuals(enemy.gameObject);
        if (enemyAlpha.Remove(enemy.GetInstanceID(), out var state) && state.Animation != null && state.Animation.skeleton != null) state.Animation.skeleton.a = state.Alpha;
    }
    internal static void HideEnemy(BaseEnemyObjectController enemy)
    {
        var skeleton = enemy.m_SkeletonAnimation?.skeleton;
        if (skeleton == null) return;
        enemyAlpha.TryAdd(enemy.GetInstanceID(), (enemy.m_SkeletonAnimation, skeleton.a));
        skeleton.a = 0;
    }
    internal static void End()
    {
        InBattle = false;
        ApplyLowSpecQuality(false);
        hiddenRoots.Clear();
        foreach (var state in renderers.Values) if (state.Renderer != null) state.Renderer.enabled = state.Enabled;
        foreach (var state in graphics.Values) if (state.Graphic != null) state.Graphic.enabled = state.Enabled;
        foreach (var state in colors.Values) if (state.Graphic != null) state.Graphic.color = state.Color;
        foreach (var state in objects.Values) if (state.Object != null) state.Object.SetActive(state.Active);
        foreach (var state in scales.Values)
            if (state.Transform != null && state.Transform.localScale == state.Applied) state.Transform.localScale = state.Original;
        foreach (var state in enemyAlpha.Values)
            if (state.Animation != null && state.Animation.skeleton != null) state.Animation.skeleton.a = state.Alpha;
        renderers.Clear();
        graphics.Clear();
        colors.Clear();
        objects.Clear();
        scales.Clear();
        enemyAlpha.Clear();
    }
    internal static bool Enabled => InBattle && enabled;
    internal static bool HasHiddenVisuals => renderers.Count != 0 || graphics.Count != 0;
    internal static bool HasHiddenEnemies => HasHiddenVisuals || enemyAlpha.Count != 0;
    internal static bool Hide(string key) => Enabled && (all || key == "Hit" && hit);

    internal static bool Wants(string name) => name switch
    {
        "Fever" => fever, "FeverBackground" => feverBackground, "FeverStars" => feverStars, "FeverTransition" => feverTransition,
        "TruePerfect" => truePerfect, "All" => all, "HitAnimation" => hitAnimation, "Hit" => hit, "HitPoints" => hitPoints,
        _ => false
    };

    internal static bool Toggled(string name) => enabled && name switch
    {
        "HitPoints" => hitPoints,
        _ => false
    };
    internal static void EffectCreated(Effect effect, GameObject instance)
    {
        if (!Enabled || instance == null) return;
        if (all) { HideVisuals(instance); return; }
        var uid = effect?.uid ?? instance.name ?? "";
        if (!effectClassificationCache.TryGetValue(uid, out var flags))
        {
            var isPerfect = uid.Contains("Perfect", StringComparison.OrdinalIgnoreCase);
            var isGreat = uid.Contains("Great", StringComparison.OrdinalIgnoreCase);
            var isPass = uid.Contains("Pass", StringComparison.OrdinalIgnoreCase);
            var isJudgement = isPerfect || isGreat || isPass;
            var isGirlFx = uid.Contains("girl_fx_atk", StringComparison.OrdinalIgnoreCase);
            var hide = isJudgement && judgement
                || perfect && isPerfect
                || great && isGreat
                || pass && isPass
                || girlHit && isGirlFx
                || hold && uid.Contains("press_top_fx", StringComparison.OrdinalIgnoreCase)
                || music && (uid.Contains("fx_score", StringComparison.Ordinal) || uid.Contains("TxtScoreGet", StringComparison.Ordinal))
                || heart && (uid.Contains("fx_hp", StringComparison.Ordinal) || uid.Contains("TxtHpGet", StringComparison.Ordinal))
                || boss && uid.Contains("boss", StringComparison.OrdinalIgnoreCase)
                || dust && uid.Contains("dust_fx", StringComparison.OrdinalIgnoreCase)
                || hurt && uid.Contains("TxtHurt", StringComparison.OrdinalIgnoreCase)
                || elfin && uid.Contains("elfin", StringComparison.OrdinalIgnoreCase);
            flags = 0;
            if (hide) flags |= EffectHide;
            if (stars && isGirlFx) flags |= EffectStars;
            if (isJudgement) flags |= EffectJudgement;
            if (effectClassificationCache.Count < 256)
                effectClassificationCache[uid] = flags;
        }
        if ((flags & EffectHide) != 0) { HideVisuals(instance); return; }
        if ((flags & EffectStars) != 0)
        {
            var starRoot = instance.transform.Find("fx_star");
            if (starRoot != null) HideVisuals(starRoot.gameObject);
        }
        if ((flags & EffectJudgement) != 0 && (judgementSize != 100 || scales.Count != 0))
        {
            var scale = judgementSize / 100f;
            var transform = instance.transform;
            var id = transform.GetInstanceID();
            var original = transform.localScale;
            // Pooled effects may still have our scale.
            if (scales.TryGetValue(id, out var old) && original == old.Applied) original = old.Original;
            var applied = original * scale;
            scales[id] = (transform, original, applied);
            transform.localScale = applied;
        }
    }
    internal static void BattleStart(PnlBattle panel)
    {
        End();
        InBattle = true;
        Snapshot();
        if (!Enabled) return;
        var comp = panel.CurrentBattleUIComp;
        if (comp != null)
        {
            if (health || score)
            {
                var before = panel.GetComponentsInChildren<RectTransform>(true)
                    .Select(t => (Object: t.gameObject, Active: t.gameObject.activeSelf)).ToArray();
                if (health) comp.HideHpAndFeverStateUI();
                if (score) comp.HideScoreValueUI();
                foreach (var state in before)
                    if (state.Object != null && state.Object.activeSelf != state.Active)
                        objects.TryAdd(state.Object.GetInstanceID(), state);
            }
            if (progress && comp.sldProgress != null) HideUi(comp.sldProgress.gameObject);
            if (pause)
            {
                // Keep the pause touch target; hide only its icon.
                var pause = panel.GetComponentsInChildren<Transform>(false)
                    .FirstOrDefault(t => t.name == "ImgPause" && t.parent?.name == "BtnPause");
                if (pause != null)
                    foreach (var graphic in pause.GetComponentsInChildren<Graphic>(true))
                    {
                        colors.TryAdd(graphic.GetInstanceID(), (graphic, graphic.color));
                        var color = graphic.color;
                        color.a = 0;
                        graphic.color = color;
                    }
            }
        }
        if (combo)
            foreach (var name in new[] { "PnlCommonUI", "PnlNewComboUI" })
                HideUi(GameObject.Find(name));
        if (background || floorOnly)
        {
            var scene = GameGlobal.gGameMusicScene;
            if (scene != null)
            {
                if (scene.scenes != null)
                {
                    foreach (var root in scene.scenes)
                        if (root != null) HideStageChildren(root.transform, floorOnly && !background);
                }
                else if (scene.scene != null) HideStageChildren(scene.scene.transform, floorOnly && !background);
            }
        }
        if (hitPoints)
            foreach (var point in Resources.FindObjectsOfTypeAll<HitPointSubControl>())
                if (point.gameObject.activeInHierarchy) HideVisuals(point.gameObject);
        if (girl)
            foreach (var controller in UnityEngine.Resources.FindObjectsOfTypeAll<GirlActionController>())
                if (controller.gameObject.activeInHierarchy)
                {
                    HideVisuals(controller.go);
                    if (controller.ghostSk != null) HideVisuals(controller.ghostSk.gameObject);
                }
        if (hideElfin)
            foreach (var elfin in UnityEngine.Resources.FindObjectsOfTypeAll<ElfinCreate>())
                if (elfin.gameObject.activeInHierarchy && elfin.m_SkeletonMecanim != null) HideVisuals(elfin.m_SkeletonMecanim.gameObject);
    }
    private static void HideStageChildren(Transform root, bool floorOnly)
    {
        // Disabling scene objects would also stop their gameplay scripts.
        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            var floor = false;
            for (var parent = renderer.transform; parent != null; parent = parent.parent)
            {
                if (parent.name.Contains("floor", StringComparison.OrdinalIgnoreCase) || parent.name.Contains("road", StringComparison.OrdinalIgnoreCase)) floor = true;
                if (parent == root) break;
            }
            if (floorOnly && floor) continue;
            renderers.TryAdd(renderer.GetInstanceID(), (renderer, renderer.enabled));
            renderer.enabled = false;
        }
    }
}

[HarmonyPatch(typeof(Effect), nameof(Effect.CreateInstance))]
internal static class EffectCreationPatch
{
    private static void Postfix(Effect __instance, GameObject __result)
    {
        if (SelectiveEffects.Enabled) Mod.Guard(() => SelectiveEffects.EffectCreated(__instance, __result));
    }
}
[HarmonyPatch(typeof(PnlBattle), nameof(PnlBattle.GameStart))]
internal static class EffectBattleStart
{
    private static void Postfix(PnlBattle __instance) => Mod.Guard(() => SelectiveEffects.BattleStart(__instance));
}
[HarmonyPatch(typeof(PnlBattle), nameof(PnlBattle.OnDestroy))]
internal static class EffectBattleEnd
{
    private static void Prefix() => Mod.Guard(SelectiveEffects.End);
}
[HarmonyPatch(typeof(FeverEffectManager), nameof(FeverEffectManager.ActivateFever))]
internal static class FeverStartPatch
{
    private static void Postfix(FeverEffectManager __instance)
    {
        if (!SelectiveEffects.Enabled || GlobalDataBase.dbTouhou?.isBadApple == true) return;
        Mod.Guard(() =>
        {
            SelectiveEffects.RestoreVisuals(__instance.gameObject);
            if (SelectiveEffects.Wants("Fever")) { SelectiveEffects.HideVisuals(__instance.gameObject); return; }
            if (SelectiveEffects.Wants("FeverBackground")) SelectiveEffects.HideVisuals(__instance.m_Background);
            if (SelectiveEffects.Wants("FeverStars") && __instance.m_Particles != null) foreach (var star in __instance.m_Particles) SelectiveEffects.HideVisuals(star);
        });
    }
}
[HarmonyPatch(typeof(FeverEffectManager), nameof(FeverEffectManager.CancelFeverEffect))]
internal static class FeverEndPatch
{
    private static void Postfix(FeverEffectManager __instance)
    {
        if (!SelectiveEffects.Enabled || !SelectiveEffects.Wants("FeverTransition") || GlobalDataBase.dbTouhou?.isBadApple == true) return;
        Mod.Guard(() =>
        {
            if (__instance.m_EndParticles != null) foreach (var particle in __instance.m_EndParticles) SelectiveEffects.HideVisuals(particle);
            SelectiveEffects.HideVisuals(__instance.gameObject);
        });
    }
}
[HarmonyPatch(typeof(JudgeDisplay), nameof(JudgeDisplay.OnEnable))]
internal static class PerfectJudgementPatch
{
    private static void Prefix(JudgeDisplay __instance)
    {
        if (SelectiveEffects.HasHiddenVisuals) Mod.Guard(() => SelectiveEffects.RestoreVisuals(__instance.gameObject));
    }
    private static void Postfix(JudgeDisplay __instance)
    {
        if (!SelectiveEffects.Enabled || !SelectiveEffects.Wants("TruePerfect")) return;
        Mod.Guard(() =>
        {
            if (BattleRoleAttributeComponent.instance?.judgeState == 0)
                SelectiveEffects.HideVisuals(__instance.gameObject);
        });
    }
}
[HarmonyPatch(typeof(AttackEffectManager), nameof(AttackEffectManager.PlayAttackEffect))]
internal static class HitEffectPatch
{
    private static void Postfix(AttackEffectManager __instance)
    {
        if (SelectiveEffects.Hide("Hit")) Mod.Guard(() => SelectiveEffects.HideVisuals(__instance.m_PlayResult));
    }
}
[HarmonyPatch(typeof(BaseEnemyObjectController), nameof(BaseEnemyObjectController.OnControllerAttacked))]
internal static class EnemyVisualPatch
{
    private static void Postfix(BaseEnemyObjectController __instance)
    {
        if (!SelectiveEffects.Enabled) return;
        Mod.Guard(() =>
        {
            if (SelectiveEffects.Wants("All") || SelectiveEffects.Wants("HitAnimation")) SelectiveEffects.HideEnemy(__instance);
            if (SelectiveEffects.Wants("Hit")) SelectiveEffects.HideVisuals(__instance.transform.Find("out_fx")?.gameObject);
        });
    }
}
[HarmonyPatch(typeof(HitPointSubControl), nameof(HitPointSubControl.Awake))]
internal static class HitPointPatch
{
    private static void Postfix(HitPointSubControl __instance)
    {
        Mod.Guard(() =>
        {
            if (SelectiveEffects.Toggled("HitPoints")) SelectiveEffects.HideVisuals(__instance.gameObject);
        });
    }
}

[HarmonyPatch(typeof(BaseEnemyObjectController), nameof(BaseEnemyObjectController.Init))]
internal static class EnemyReusePatch
{
    private static void Prefix(BaseEnemyObjectController __instance)
    {
        if (SelectiveEffects.HasHiddenEnemies) Mod.Guard(() => SelectiveEffects.RestoreEnemy(__instance));
    }
}

[HarmonyPatch(typeof(Effect), nameof(Effect.Reset))]
internal static class EffectReusePatch
{
    private static void Prefix(GameObject go)
    {
        if (SelectiveEffects.HasHiddenVisuals) Mod.Guard(() => SelectiveEffects.RestoreVisuals(go));
    }
}

[HarmonyPatch(typeof(StatisticsManager), nameof(StatisticsManager.OnBattleEnd))]
internal static class EffectResultsCleanup
{
    private static void Prefix() => Mod.Guard(SelectiveEffects.End);
}

[HarmonyPatch(typeof(Il2CppFormulaBase.StageBattleComponent), nameof(Il2CppFormulaBase.StageBattleComponent.Exit))]
internal static class EffectBattleExitCleanup
{
    private static void Prefix() => Mod.Guard(SelectiveEffects.End);
}
