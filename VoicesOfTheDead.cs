using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;

namespace VoicesOfTheDead;

[BepInPlugin("Nisile.VoicesOfTheDead", "VoicesOfTheDead", "1.0.0")]
public class VoicesOfTheDead : BaseUnityPlugin
{
    internal static VoicesOfTheDead Instance { get; private set; } = null!;
    internal new static ManualLogSource Logger => Instance._logger;
    private ManualLogSource _logger => base.Logger;
    internal Harmony? Harmony { get; set; }

    private static ConfigEntry<KeyboardShortcut> _toggleKey = null!;
    private static ConfigEntry<KeyboardShortcut> _toggleProximityKey = null!;

    // Начальные значения: Dead Listen: OFF, Proximity: 3D
    internal static bool ListenDead = false;
    internal static bool Proximity3D = true;

    internal static ConfigEntry<float> DeadPitchMultiplier = null!;
    internal static ConfigEntry<float> DeadPlayerVolume = null!;
    internal static ConfigEntry<float> ProximityMaxDistance = null!;

    internal static string HudMessage = string.Empty;
    internal static float HudMessageTimer;

    internal sealed class VoiceState
    {
        public bool MixerApplied;
        public bool AudioVolApplied;
        public float AudioBaseVol = 1f;
        public float AudioLastVol;
        public bool TtsVolApplied;
        public float TtsBaseVol = 1f;
        public float TtsLastVol;
    }

    private static readonly ConditionalWeakTable<PlayerVoiceChat, VoiceState> States = new();

    internal static VoiceState GetState(PlayerVoiceChat pvc)
    {
        return States.GetOrCreateValue(pvc);
    }

    internal static void ApplyVolume(AudioSource src, ref bool applied, ref float baseVol, ref float last, float factor)
    {
        float current = src.volume;
        if (!applied || Mathf.Abs(current - last) > 0.0001f)
        {
            baseVol = current;
            applied = true;
        }
        float target = baseVol * factor;
        src.volume = target;
        last = target;
    }

    internal static void RestoreVolume(AudioSource src, ref bool applied, ref float baseVol, ref float last)
    {
        if (applied && Mathf.Abs(src.volume - last) <= 0.0001f)
            src.volume = baseVol;
        applied = false;
        last = 0f;
    }

    private void Awake()
    {
        Instance = this;
        this.gameObject.transform.parent = null;
        this.gameObject.hideFlags = HideFlags.HideAndDontSave;

        _toggleKey = Config.Bind(
            "General",
            "ToggleKey",
            new KeyboardShortcut(KeyCode.F8),
            "Клавиша переключения прослушивания мёртвых");

        _toggleProximityKey = Config.Bind(
            "General",
            "ToggleProximityKey",
            new KeyboardShortcut(KeyCode.F9),
            "Клавиша переключения 2D/3D режима голоса мёртвых");

        DeadPitchMultiplier = Config.Bind(
            "Audio",
            "DeadPitchMultiplier",
            0.9f,
            new ConfigDescription(
                "Множитель высоты тона голоса мёртвых (1.0 = обычный, 0.9 = чуть ниже).",
                new AcceptableValueRange<float>(0.5f, 1.5f)));

        DeadPlayerVolume = Config.Bind(
            "Audio",
            "DeadPlayerVolume",
            0.5f,
            new ConfigDescription(
                "Множитель громкости голоса мёртвых (1.0 = как у живых; 0.5 = в 2 раза тише).",
                new AcceptableValueRange<float>(0f, 2f)));

        ProximityMaxDistance = Config.Bind(
            "Audio",
            "ProximityMaxDistance",
            20f,
            new ConfigDescription(
                "Максимальная дистанция слышимости голоса мёртвых в 3D-режиме (в метрах).",
                new AcceptableValueRange<float>(1f, 60f)));

        var overlayObj = new GameObject("DeadVoiceHudOverlay");
        UnityEngine.Object.DontDestroyOnLoad(overlayObj);
        overlayObj.hideFlags = HideFlags.HideAndDontSave;
        overlayObj.AddComponent<DeadSpectateOverlay>();

        Patch();

        Logger.LogInfo($"{Info.Metadata.GUID} v{Info.Metadata.Version} has loaded!");
        Logger.LogInfo($"Initial state: ListenDead={ListenDead}, Proximity={(Proximity3D ? "3D" : "2D")}, DeadVolume={DeadPlayerVolume.Value:0.00}");
    }

    private void Update()
    {
        if (_toggleKey.Value.IsDown())
        {
            ListenDead = !ListenDead;
            Logger.LogInfo($"Dead listen: {(ListenDead ? "ON" : "OFF")}");

            HudMessage = ListenDead ? "Dead Voice: ON" : "Dead Voice: OFF";
            HudMessageTimer = 2.5f;
        }

        if (_toggleProximityKey.Value.IsDown())
        {
            Proximity3D = !Proximity3D;
            Logger.LogInfo($"Dead proximity: {(Proximity3D ? "3D" : "2D")}");

            HudMessage = Proximity3D ? "3D" : "2D";
            HudMessageTimer = 2.5f;
        }
    }

    internal static bool IsLocalDead()
    {
        var local = PlayerAvatar.instance;
        return local != null && (local.deadSet || local.isDisabled);
    }

    internal static bool InMainGameplay()
    {
        var rm = RunManager.instance;
        if (rm == null || rm.levelCurrent == null)
            return false;

        var level = rm.levelCurrent;
        if (level == rm.levelLobby ||
            level == rm.levelLobbyMenu ||
            level == rm.levelMainMenu ||
            level == rm.levelSplashScreen ||
            level == rm.levelTutorial ||
            level == rm.levelRecording)
            return false;

        return GameDirector.instance != null &&
               GameDirector.instance.currentState == GameDirector.gameState.Main &&
               !SemiFunc.MenuLevel() &&
               SemiFunc.IsMultiplayer();
    }

    internal static bool ShouldShowDeadList()
    {
        if (!ListenDead || IsLocalDead() || !InMainGameplay() || PlayerAvatar.instance == null)
            return false;

        var players = GameDirector.instance.PlayerList;
        for (int i = 0; i < players.Count; i++)
        {
            var p = players[i];
            if (p != null && !p.isLocal && p.isDisabled)
                return true;
        }

        return false;
    }

    internal void Patch()
    {
        Harmony ??= new Harmony(Info.Metadata.GUID);
        Harmony.PatchAll();
    }

    internal void Unpatch()
    {
        Harmony?.UnpatchSelf();
    }
}

internal static class CachedReflection
{
    internal static readonly FieldInfo? SpectateCameraInstanceField =
        AccessTools.Field(typeof(SpectateCamera), "instance");

    internal static readonly MethodInfo ShouldShowDeadListMethod =
        AccessTools.Method(typeof(VoicesOfTheDead), nameof(VoicesOfTheDead.ShouldShowDeadList));
}

[HarmonyPatch(typeof(MenuSpectateList), nameof(MenuSpectateList.Update))]
internal static class MenuSpectateListUpdateTranspiler
{
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var codes = new List<CodeInstruction>(instructions);

        int semiUIScootIndex = -1;
        for (int i = 0; i < codes.Count; i++)
        {
            if (codes[i].operand is MethodInfo mi && mi.Name == "SemiUIScoot")
            {
                semiUIScootIndex = i;
                break;
            }
        }

        if (semiUIScootIndex < 0)
        {
            VoicesOfTheDead.Logger.LogWarning("[MenuSpectateList Transpiler] SemiUIScoot call not found, skipping.");
            return codes;
        }

        int lastRetIndex = -1;
        for (int i = semiUIScootIndex - 1; i >= 0; i--)
        {
            if (codes[i].opcode == OpCodes.Ret)
            {
                lastRetIndex = i;
                break;
            }
        }

        if (lastRetIndex < 0 || lastRetIndex + 1 >= codes.Count)
        {
            VoicesOfTheDead.Logger.LogWarning("[MenuSpectateList Transpiler] Ret before SemiUIScoot not found, skipping.");
            return codes;
        }

        int targetIndex = lastRetIndex + 1;

        int instanceLoadIndex = -1;
        for (int i = 0; i < codes.Count; i++)
        {
            if (codes[i].opcode == OpCodes.Ldsfld &&
                CachedReflection.SpectateCameraInstanceField != null &&
                Equals(codes[i].operand, CachedReflection.SpectateCameraInstanceField))
            {
                instanceLoadIndex = i;
                break;
            }
        }

        if (instanceLoadIndex < 0)
        {
            VoicesOfTheDead.Logger.LogWarning("[MenuSpectateList Transpiler] SpectateCamera.instance load not found, skipping.");
            return codes;
        }

        var continueLabel = new Label();
        codes[targetIndex].labels.Add(continueLabel);

        var bypass = new List<CodeInstruction>
        {
            new CodeInstruction(OpCodes.Call, CachedReflection.ShouldShowDeadListMethod),
            new CodeInstruction(OpCodes.Brtrue, continueLabel)
        };

        var movedLabels = new List<Label>(codes[instanceLoadIndex].labels);
        codes[instanceLoadIndex].labels.Clear();
        bypass[0].labels.AddRange(movedLabels);

        codes.InsertRange(instanceLoadIndex, bypass);

        VoicesOfTheDead.Logger.LogInfo("[MenuSpectateList Transpiler] Patched Update() successfully.");
        return codes;
    }
}

public class DeadSpectateOverlay : MonoBehaviour
{
    private GUIStyle? _hudStyle;
    private Texture2D? _hudBg;

    private void Update()
    {
        if (VoicesOfTheDead.HudMessageTimer > 0f)
            VoicesOfTheDead.HudMessageTimer -= Time.unscaledDeltaTime;
    }

    private void OnGUI()
    {
        if (VoicesOfTheDead.HudMessageTimer <= 0f || string.IsNullOrEmpty(VoicesOfTheDead.HudMessage))
            return;

        if (_hudStyle == null)
        {
            _hudStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 16,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                normal = { textColor = Color.white }
            };

            _hudBg = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            _hudBg.SetPixel(0, 0, new Color(0f, 0f, 0f, 0.65f));
            _hudBg.Apply();
            _hudBg.hideFlags = HideFlags.HideAndDontSave;
        }

        float alpha = Mathf.Clamp01(VoicesOfTheDead.HudMessageTimer / 0.5f);
        Color prevColor = GUI.color;

        GUI.color = new Color(1f, 1f, 1f, alpha);
        var rect = new Rect((Screen.width - 480f) * 0.5f, 20f, 480f, 32f);
        GUI.DrawTexture(rect, _hudBg!);

        _hudStyle!.normal.textColor = new Color(1f, 0.78f, 0.32f, alpha);
        GUI.Label(rect, VoicesOfTheDead.HudMessage, _hudStyle);

        GUI.color = prevColor;
    }

    private void OnDestroy()
    {
        if (_hudBg != null)
            Destroy(_hudBg);
    }
}

[HarmonyPatch(typeof(PlayerVoiceChat))]
internal static class PlayerVoiceChatPatches
{
    [HarmonyPatch(nameof(PlayerVoiceChat.ToggleMixer), new[] { typeof(bool), typeof(bool) })]
    [HarmonyPostfix]
    private static void ToggleMixerPostfix(
        PlayerVoiceChat __instance,
        bool _lobby,
        PhotonView ___photonView,
        AudioSource ___audioSource,
        PlayerAvatar ___playerAvatar,
        ref bool ___inLobbyMixer)
    {
        if (!_lobby || !VoicesOfTheDead.InMainGameplay())
            return;

        if (__instance == null || ___photonView == null || ___audioSource == null)
            return;

        if (___photonView.IsMine)
        {
            if (___playerAvatar != null && ___playerAvatar.deadSet)
                ___inLobbyMixer = true;
            return;
        }

        if (___playerAvatar == null || !___playerAvatar.deadSet)
            return;

        if (VoicesOfTheDead.IsLocalDead())
            return;

        bool listen = VoicesOfTheDead.ListenDead;
        ___audioSource.outputAudioMixerGroup = listen
            ? __instance.mixerMicrophoneSound
            : __instance.mixerMicrophoneSpectate;

        if (__instance.ttsAudioSource != null)
        {
            __instance.ttsAudioSource.outputAudioMixerGroup = listen
                ? __instance.mixerTTSSound
                : __instance.mixerTTSSpectate;
        }

        if (listen)
            VoicesOfTheDead.GetState(__instance).MixerApplied = true;
    }

    [HarmonyPatch(nameof(PlayerVoiceChat.LateUpdate))]
    [HarmonyPostfix]
    private static void LateUpdatePostfix(
        PlayerVoiceChat __instance,
        PhotonView ___photonView,
        AudioSource ___audioSource,
        PlayerAvatar ___playerAvatar,
        ref bool ___inLobbyMixer)
    {
        if (!VoicesOfTheDead.InMainGameplay())
            return;

        if (__instance == null || ___photonView == null || ___audioSource == null)
            return;

        if (___photonView.IsMine)
        {
            if (___playerAvatar != null && ___playerAvatar.deadSet)
                ___inLobbyMixer = true;
            return;
        }

        if (___playerAvatar == null || !___playerAvatar.deadSet)
            return;

        var state = VoicesOfTheDead.GetState(__instance);
        var tts = __instance.ttsAudioSource;

        if (VoicesOfTheDead.IsLocalDead() || !VoicesOfTheDead.ListenDead)
        {
            if (state.MixerApplied)
            {
                ___audioSource.outputAudioMixerGroup = __instance.mixerMicrophoneSpectate;
                VoicesOfTheDead.RestoreVolume(___audioSource, ref state.AudioVolApplied, ref state.AudioBaseVol, ref state.AudioLastVol);

                if (tts != null)
                {
                    tts.outputAudioMixerGroup = __instance.mixerTTSSpectate;
                    VoicesOfTheDead.RestoreVolume(tts, ref state.TtsVolApplied, ref state.TtsBaseVol, ref state.TtsLastVol);
                }

                state.MixerApplied = false;
            }
            return;
        }

        ___audioSource.outputAudioMixerGroup = __instance.mixerMicrophoneSound;
        if (tts != null)
            tts.outputAudioMixerGroup = __instance.mixerTTSSound;
        state.MixerApplied = true;

        float volume;
        if (!VoicesOfTheDead.Proximity3D)
        {
            volume = VoicesOfTheDead.DeadPlayerVolume.Value;
        }
        else
        {
            var localAvatar = PlayerAvatar.instance;
            Vector3 localPos = localAvatar != null ? localAvatar.transform.position : Vector3.zero;

            Vector3 deadPos = ___playerAvatar.transform.position;
            var deathHead = ___playerAvatar.playerDeathHead;
            if (deathHead != null && deathHead.gameObject.activeInHierarchy)
            {
                if (deathHead.physGrabObject != null)
                    deadPos = deathHead.physGrabObject.centerPoint;
                else
                    deadPos = deathHead.transform.position;
            }

            float dist = Vector3.Distance(localPos, deadPos);
            float maxDist = VoicesOfTheDead.ProximityMaxDistance.Value;
            float factor = maxDist > 0.001f ? Mathf.Clamp01(1f - dist / maxDist) : 1f;
            volume = VoicesOfTheDead.DeadPlayerVolume.Value * factor;
        }

        VoicesOfTheDead.ApplyVolume(___audioSource, ref state.AudioVolApplied, ref state.AudioBaseVol, ref state.AudioLastVol, volume);
        if (tts != null)
            VoicesOfTheDead.ApplyVolume(tts, ref state.TtsVolApplied, ref state.TtsBaseVol, ref state.TtsLastVol, volume);

        // Питч применяется напрямую к AudioSource, без вызова OverridePitch,
        // чтобы мод не зависел от других модов (например, VoiceFxDisabler).
        float targetPitch = VoicesOfTheDead.DeadPitchMultiplier.Value;
        if (Mathf.Abs(targetPitch - 1f) > 0.001f)
        {
            ___audioSource.pitch *= targetPitch;
            if (tts != null)
                tts.pitch *= targetPitch;
        }
    }
}
