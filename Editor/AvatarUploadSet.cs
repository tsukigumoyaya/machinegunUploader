using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace MachinegunUploader.Editor
{
    /// <summary>アップロードセットに登録された prefab 1 件分の情報(エントリ)。FR-01 / FR-11。</summary>
    [Serializable]
    internal sealed class AvatarUploadEntry
    {
        // prefab のリネーム・移動に追従できるよう GUID ベースで保持する(FR-11)
        public string prefabGuid = "";
        public bool selected = true;

        public GameObject LoadPrefab()
        {
            if (string.IsNullOrEmpty(prefabGuid)) return null;
            var path = AssetDatabase.GUIDToAssetPath(prefabGuid);
            if (string.IsNullOrEmpty(path)) return null;
            return AssetDatabase.LoadAssetAtPath<GameObject>(path);
        }
    }

    /// <summary>
    /// アップロード対象の prefab 一覧と設定を保持するアセット(アップロードセット)。FR-11。
    /// 用途別に複数作成して使い分けられる。
    /// </summary>
    [CreateAssetMenu(fileName = "AvatarUploadSet", menuName = "VRChat/連続アバターアップローダー/アップロードセット")]
    internal sealed class AvatarUploadSet : ScriptableObject
    {
        public const int CurrentDataVersion = 1;

        // ツール更新時に旧アセットを読み込むためのバージョン番号(NFR-06)
        public int dataVersion = CurrentDataVersion;

        public List<AvatarUploadEntry> entries = new List<AvatarUploadEntry>();

        // 失敗時動作: false = 次のエントリへ続行(既定) / true = 全体を停止(FR-07)
        public bool stopOnFailure;

        // エントリ間の待機時間(秒)。レートリミット・サーバー負荷対策(FR-09)
        [Range(0f, 300f)] public float waitSeconds = 5f;

        void OnValidate()
        {
            // 将来 dataVersion を上げた際は、ここに旧バージョンからのマイグレーション処理を追加する
            if (dataVersion < CurrentDataVersion) dataVersion = CurrentDataVersion;
        }
    }
}
