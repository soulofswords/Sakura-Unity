using System;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using UnityEngine.UIElements;

namespace Sakura.Unity
{
    // All checks are local. Never collect screen images, microphone audio or title history.
    public sealed class SakuraDiscretion
    {
        const string Prefix = "Sakura.Discretion.";
        bool detect = PlayerPrefs.GetInt(Prefix + "Detect", 1) != 0;
        bool scheduled = PlayerPrefs.GetInt(Prefix + "Scheduled", 0) != 0;
        int start = PlayerPrefs.GetInt(Prefix + "Start", 22), end = PlayerPrefs.GetInt(Prefix + "End", 7);
        float next;
        Label status;
        public bool Quiet { get; private set; }
        public static bool During(int hour, int from, int until) =>
            from < until ? hour >= from && hour < until : from > until && (hour >= from || hour < until);

        public static bool MeetingTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return false;
            string t = title.ToLowerInvariant();
            return t.StartsWith("meet - ") || t.StartsWith("zoom meeting") || t.StartsWith("zoom workplace - meeting") || t.StartsWith("zoom webinar")
                || t.StartsWith("powerpoint slide show") || t.Contains(" - jitsi meet") || t.Contains(" - presenting - ")
                || (t.Contains("microsoft teams") && (t.Contains("meeting with ") || t.Contains("call with ") || t.Contains(" | meeting | ")));
        }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        delegate bool Visit(IntPtr window, IntPtr unused);
        [DllImport("user32.dll")] static extern bool EnumWindows(Visit callback, IntPtr unused);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr window, StringBuilder text, int max);
        [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
        static readonly StringBuilder title = new StringBuilder(256);
        static readonly Visit visitor = Check;
        static bool found;
        [AOT.MonoPInvokeCallback(typeof(Visit))]
        static bool Check(IntPtr window, IntPtr unused)
        {
            if (IsWindowVisible(window) && GetWindowText(window, title, title.Capacity) > 0 && MeetingTitle(title.ToString()))
                found = true;
            return !found;
        }
#endif
        static bool Meeting()
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (SHQueryUserNotificationState(out int state) == 0 && state == 4) return true;
            found = false;
            EnumWindows(visitor, IntPtr.Zero);
            return found;
#else
            return false;
#endif
        }

        public void Tick(bool companion, bool recording)
        {
            if (!companion) { Quiet = false; next = 0; return; }
            if (Time.unscaledTime < next && !recording) return;
            next = Time.unscaledTime + 2;
            string why = scheduled && During(DateTime.Now.Hour, start, end) ? "Quiet hours"
                : detect && (recording || Meeting()) ? "Meeting or presentation" : null;
            Quiet = why != null;
            if (status?.panel != null) status.text = Quiet ? why + " · text replies only" : "Normal replies";
        }

        public void Build(VisualElement parent)
        {
            var card = new VisualElement(); card.AddToClassList("card"); parent.Add(card);
            var heading = new Label("Quiet mode"); heading.AddToClassList("card-title"); card.Add(heading);
            void Option(string label, string key, bool value, Action<bool> change)
            {
                var toggle = new Toggle(label) { value = value };
                toggle.RegisterValueChangedCallback(e => { change(e.newValue); PlayerPrefs.SetInt(Prefix + key, e.newValue ? 1 : 0); next = 0; });
                card.Add(toggle);
            }
            Option("Quiet during meetings and presentations", "Detect", detect, v => detect = v);
            Option("Use quiet hours", "Scheduled", scheduled, v => scheduled = v);
            void Hour(string label, string key, int value, Action<int> change)
            {
                var hours = new System.Collections.Generic.List<string>();
                for (int i = 0; i < 24; i++) hours.Add(i.ToString("00") + ":00");
                var field = new DropdownField(label, hours, Mathf.Clamp(value, 0, 23));
                field.RegisterValueChangedCallback(e => { change(field.index); PlayerPrefs.SetInt(Prefix + key, field.index); next = 0; });
                card.Add(field);
            }
            Hour("From", "Start", start, v => start = v);
            Hour("Until", "End", end, v => end = v);
            status = new Label(); card.Add(status); next = 0;
        }
    }
}
