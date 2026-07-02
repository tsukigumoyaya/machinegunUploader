using System.Linq;
using UnityEditor;
using UnityEngine;

namespace MachinegunUploader.Editor
{
    /// <summary>Project ビューで選択中の prefab 群を右クリックメニューから一括登録する(FR-01)。</summary>
    internal static class ProjectContextMenu
    {
        const string MenuPath = "Assets/連続アバターアップローダーに追加";

        [MenuItem(MenuPath, false, 1200)]
        static void AddSelection()
        {
            var window = MachinegunUploaderWindow.OpenWindow();
            window.AddPrefabs(Selection.gameObjects.Where(IsAvatarPrefab));
        }

        [MenuItem(MenuPath, true)]
        static bool ValidateAddSelection()
            => Selection.gameObjects.Any(IsAvatarPrefab);

        static bool IsAvatarPrefab(GameObject go)
            => go != null && EditorUtility.IsPersistent(go) && SdkBridge.HasAvatarDescriptor(go);
    }
}
