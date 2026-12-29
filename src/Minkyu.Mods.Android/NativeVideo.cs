using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace Minkyu.Mods;

// VideoPlayer has native calls but no IL2CPP class in this build.
internal sealed class NativeVideo
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr AddComponent(IntPtr self, IntPtr name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr PointerGetter(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ActionCall(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PointerSetter(IntPtr self, IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void IntSetter(IntPtr self, int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void BoolSetter(IntPtr self, [MarshalAs(UnmanagedType.I1)] bool value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FloatSetter(IntPtr self, float value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void DoubleSetter(IntPtr self, double value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] private delegate bool BoolGetter(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate double DoubleGetter(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate long LongGetter(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint UIntGetter(IntPtr self);

    private static AddComponent addComponentCall;
    private static BoolSetter setPlayOnAwake, setSkipOnDrop;
    private static IntSetter setRenderMode, setAudioOutputMode, setAspectRatio;
    private static PointerSetter setTargetCamera, setUrl;
    private static FloatSetter setTargetCameraAlpha, setPlaybackSpeed;
    private static BoolGetter getIsPrepared, getIsPlaying, getCanSetTime, getCanSetPlaybackSpeed;
    private static UIntGetter getWidth, getHeight;
    private static PointerGetter getTexture;
    private static DoubleGetter getTime, getLength;
    private static DoubleSetter setTime;
    private static LongGetter getFrame;
    private static ActionCall prepareCall, playCall, pauseCall, stopCall;
    private static bool optionalResolved;

    private readonly Component component;
    private IntPtr Pointer => component.Pointer;

    private static T TryResolve<T>(string method) where T : Delegate
    {
        var pointer = IL2CPP.il2cpp_resolve_icall("UnityEngine.Video.VideoPlayer::" + method);
        return pointer == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(pointer);
    }

    private static T Resolve<T>(ref T slot, string method) where T : Delegate
    {
        if (slot != null) return slot;
        var call = TryResolve<T>(method);
        if (call == null) throw new MissingMethodException("Unity video call unavailable: " + method);
        slot = call;
        return call;
    }

    private static void EnsureOptionalResolved()
    {
        if (optionalResolved) return;
        getLength = TryResolve<DoubleGetter>("get_length()");
        getFrame = TryResolve<LongGetter>("get_frame()");
        optionalResolved = true;
    }

    internal NativeVideo(GameObject owner)
    {
        if (addComponentCall == null)
        {
            var add = IL2CPP.il2cpp_resolve_icall("UnityEngine.GameObject::AddComponentInternal(System.String)");
            if (add == IntPtr.Zero) throw new MissingMethodException("Unity native component creation unavailable");
            addComponentCall = Marshal.GetDelegateForFunctionPointer<AddComponent>(add);
        }
        var pointer = addComponentCall(owner.Pointer, IL2CPP.ManagedStringToIl2Cpp("VideoPlayer"));
        if (pointer == IntPtr.Zero) throw new InvalidOperationException("Unity video component unavailable");
        component = new Component(pointer);
        EnsureOptionalResolved();
    }

    internal void Configure(string file, Camera camera, float opacity)
    {
        Resolve(ref setPlayOnAwake, "set_playOnAwake(System.Boolean)")(Pointer, false);
        Resolve(ref setRenderMode, "set_renderMode(UnityEngine.Video.VideoRenderMode)")(Pointer, (int)UnityEngine.Video.VideoRenderMode.APIOnly);
        Resolve(ref setTargetCamera, "set_targetCamera(UnityEngine.Camera)")(Pointer, camera.Pointer);
        Resolve(ref setTargetCameraAlpha, "set_targetCameraAlpha(System.Single)")(Pointer, opacity);
        Resolve(ref setAudioOutputMode, "set_audioOutputMode(UnityEngine.Video.VideoAudioOutputMode)")(Pointer, (int)UnityEngine.Video.VideoAudioOutputMode.None);
        Resolve(ref setAspectRatio, "set_aspectRatio(UnityEngine.Video.VideoAspectRatio)")(Pointer, (int)UnityEngine.Video.VideoAspectRatio.FitOutside);
        Resolve(ref setSkipOnDrop, "set_skipOnDrop(System.Boolean)")(Pointer, true);
        Resolve(ref setUrl, "set_url(System.String)")(Pointer, IL2CPP.ManagedStringToIl2Cpp(file));
    }

    internal bool isPrepared => Resolve(ref getIsPrepared, "get_isPrepared()")(Pointer);
    internal bool isPlaying => Resolve(ref getIsPlaying, "get_isPlaying()")(Pointer);
    internal bool canSetTime => Resolve(ref getCanSetTime, "get_canSetTime()")(Pointer);
    internal bool canSetPlaybackSpeed => Resolve(ref getCanSetPlaybackSpeed, "get_canSetPlaybackSpeed()")(Pointer);
    internal uint width => Resolve(ref getWidth, "get_width()")(Pointer);
    internal uint height => Resolve(ref getHeight, "get_height()")(Pointer);
    internal Texture Texture
    {
        get
        {
            var pointer = Resolve(ref getTexture, "get_texture()")(Pointer);
            return pointer == IntPtr.Zero ? null : new Texture(pointer);
        }
    }
    internal double time
    {
        get => Resolve(ref getTime, "get_time()")(Pointer);
        set => Resolve(ref setTime, "set_time(System.Double)")(Pointer, value);
    }
    internal double length => getLength != null ? getLength(Pointer) : double.PositiveInfinity;
    internal long frame => getFrame != null ? getFrame(Pointer) : -1;
    internal float playbackSpeed { set => Resolve(ref setPlaybackSpeed, "set_playbackSpeed(System.Single)")(Pointer, value); }
    internal void Prepare() => Resolve(ref prepareCall, "Prepare()")(Pointer);
    internal void Play() => Resolve(ref playCall, "Play()")(Pointer);
    internal void Pause() => Resolve(ref pauseCall, "Pause()")(Pointer);
    internal void Stop()
    {
        if (component != null) Resolve(ref stopCall, "Stop()")(Pointer);
    }
}
