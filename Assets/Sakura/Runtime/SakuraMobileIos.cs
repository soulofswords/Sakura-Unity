#if UNITY_IOS && !UNITY_EDITOR
using System;
using System.Runtime.InteropServices;

namespace Sakura.Unity
{
    public sealed partial class SakuraMobile
    {
        [DllImport("__Internal")] private static extern int SakuraIosReadPreferences(out IntPtr json);
        [DllImport("__Internal")] private static extern void SakuraIosReleasePreferences(IntPtr json);
        [DllImport("__Internal")] private static extern int SakuraIosSavePreferences([MarshalAs(UnmanagedType.LPUTF8Str)] string json);

        [DllImport("__Internal")] private static extern void SakuraIosChooseModel(string receiver, long maxBytes);
        [DllImport("__Internal")] private static extern void SakuraIosFinishImport([MarshalAs(UnmanagedType.LPUTF8Str)] string path);
        [DllImport("__Internal")] private static extern void SakuraIosListen(string language, string receiver, int revision);
        [DllImport("__Internal")] private static extern void SakuraIosFinishListening(string receiver, int revision);
        [DllImport("__Internal")] private static extern void SakuraIosCancelListening();
        [DllImport("__Internal")] private static extern void SakuraIosSpeak([MarshalAs(UnmanagedType.LPUTF8Str)] string text, string language, string receiver, int revision);
        [DllImport("__Internal")] private static extern void SakuraIosStopSpeaking();

        [UnityEngine.Scripting.Preserve]
        public void OnIosSpeechState(string result)
        {
            int separator = result.IndexOf(':');
            if (separator < 0 || !int.TryParse(result.Substring(0, separator), out int revision) || revision != speechRevision) return;
            string state = result.Substring(separator + 1);
            if (state == "error") SetStatus("The iPhone’s speech voice is unavailable.");
            else OnSpeechState(state);
        }

        private static string LoadIosPreferences()
        {
            if (SakuraIosReadPreferences(out IntPtr json) != 0)
                throw new System.IO.IOException("Sakura settings could not be read from the iPhone Keychain.");
            if (json == IntPtr.Zero) return "";
            try { return Marshal.PtrToStringUTF8(json); }
            finally { SakuraIosReleasePreferences(json); }
        }
    }
}
#endif
