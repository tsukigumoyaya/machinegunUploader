using UnityEditor;

namespace MachinegunUploader.Editor
{
    /// <summary>UI 文言の簡易ローカライズ(日本語 / 英語)。NFR-05。</summary>
    internal static class L
    {
        const string PrefKey = "MachinegunUploader.English";
        static bool? _english;

        public static bool English
        {
            get
            {
                _english ??= EditorPrefs.GetBool(PrefKey, false);
                return _english.Value;
            }
            set
            {
                if (_english == value) return;
                _english = value;
                EditorPrefs.SetBool(PrefKey, value);
            }
        }

        public static string T(string ja, string en) => English ? en : ja;
    }
}
