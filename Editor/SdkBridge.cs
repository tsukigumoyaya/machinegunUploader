using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using VRC.Core;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3A.Editor;
using VRC.SDKBase.Editor.Api;

namespace MachinegunUploader.Editor
{
    /// <summary>
    /// VRChat SDK(Public SDK API)への依存をこのクラスに集約する(NFR-01 / NFR-03)。
    /// SDK のバージョンアップで API に破壊的変更が入った場合は、原則ここだけを修正すればよい。
    /// リフレクション・内部 API・Web API の直接呼び出しは行わない。
    /// </summary>
    internal static class SdkBridge
    {
        public static bool IsLoggedIn => APIUser.IsLoggedIn;

        /// <summary>SDK コントロールパネルを開く(Public SDK API はパネルが開いていないとビルダーを取得できない)。</summary>
        public static void OpenControlPanel()
        {
            EditorWindow.GetWindow<VRCSdkControlPanel>();
        }

        public static bool TryGetBuilder(out IVRCSdkAvatarBuilderApi builder)
            => VRCSdkControlPanel.TryGetBuilder(out builder);

        /// <summary>パネルを開き、ビルダーが取得可能になるまで待機する。</summary>
        public static async Task<bool> WaitForBuilderAsync(int timeoutMilliseconds)
        {
            OpenControlPanel();
            var elapsed = 0;
            while (elapsed <= timeoutMilliseconds)
            {
                if (TryGetBuilder(out _)) return true;
                await Task.Delay(250);
                elapsed += 250;
            }
            return false;
        }

        public static Task<VRCAvatar> GetAvatar(string blueprintId, CancellationToken cancellationToken)
            => VRCApi.GetAvatar(blueprintId, true, cancellationToken: cancellationToken);

        public static Task BuildAndUpload(IVRCSdkAvatarBuilderApi builder, GameObject sceneInstance, VRCAvatar avatar, CancellationToken cancellationToken)
            => builder.BuildAndUpload(sceneInstance, avatar, cancellationToken: cancellationToken);

        public static bool IsUploading(IVRCSdkAvatarBuilderApi builder)
        {
            // enum 型を直接参照せず名前で比較し、SDK 側の enum 定義移動の影響を受けにくくする
            try
            {
                return builder.UploadState.ToString() == "Uploading";
            }
            catch
            {
                return false;
            }
        }

        public static string GetBlueprintId(GameObject prefabOrInstance)
        {
            if (prefabOrInstance == null) return null;
            var pipeline = prefabOrInstance.GetComponent<PipelineManager>();
            return pipeline != null ? pipeline.blueprintId : null;
        }

        public static bool HasAvatarDescriptor(GameObject prefab)
            => prefab != null && prefab.GetComponent<VRCAvatarDescriptor>() != null;
    }
}
