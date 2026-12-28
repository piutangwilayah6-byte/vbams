using System.Runtime.InteropServices;

namespace CardboardXR.Demos.Labels
{
    // C# bridge to Assets/Plugins/iOS/VbamsAudioSession.mm.
    public static class VbamsAudioBridge
    {
#if UNITY_IOS && !UNITY_EDITOR
        [DllImport("__Internal")] static extern bool Vbams_ConfigureAudioSession();
        [DllImport("__Internal")] static extern void Vbams_DeactivateAudioSession();
        [DllImport("__Internal")] static extern bool Vbams_IsAudioInterrupted();

        public static bool ConfigureAudioSession() => Vbams_ConfigureAudioSession();
        public static void DeactivateAudioSession() => Vbams_DeactivateAudioSession();
        public static bool IsAudioInterrupted => Vbams_IsAudioInterrupted();
#else
        public static bool ConfigureAudioSession() => true;
        public static void DeactivateAudioSession() { }
        public static bool IsAudioInterrupted => false;
#endif
    }
}
