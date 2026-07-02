using UnityEngine;

namespace MachinegunUploader.Editor
{
    /// <summary>アップロード開始前の事前バリデーション(FR-08)。</summary>
    internal static class Preflight
    {
        /// <summary>
        /// エントリ単体を検査し、問題があればスキップ理由(表示用文言)を返す。問題なければ null。
        /// </summary>
        public static string CheckEntry(GameObject prefab)
        {
            if (prefab == null)
                return L.T("prefab が見つかりません(Missing 参照)", "Prefab is missing");

            if (!SdkBridge.HasAvatarDescriptor(prefab))
                return L.T("VRCAvatarDescriptor がありません", "No VRCAvatarDescriptor");

            // 本ツールの主対象は「アップロード済みアバターの更新」。ID なしは警告してスキップ(FR-10)
            if (string.IsNullOrEmpty(SdkBridge.GetBlueprintId(prefab)))
                return L.T("Blueprint ID がありません(新規アバターは対象外)", "No Blueprint ID (new avatars are not supported)");

            return null;
        }
    }
}
