using System.Collections.Generic;
using System.Linq;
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

        // === 著作権同意(Copyright Ownership Agreement)対策 =========================
        //
        // SDK 3.8.0 以降、アップロード時にアバター毎に「著作権同意モーダル」が表示され、
        // 手動で OK を押さないと処理が進まない。連続アップロードを無人で成立させるため、
        // ビルド前に以下の 2 段構えで同意を済ませておく。
        //
        //  1. サーバー側の同意記録: Public SDK API(VRCApi)で同意を記録する(NFR-01 準拠)
        //  2. ローカルのモーダル抑止: SDK が参照する SessionState リストに Blueprint ID を
        //     登録し、ビルド中にモーダルが出ないようにする
        //
        // 2. のキー名・形式は SDK の内部実装に依存する(NFR-01 の例外)。SDK 更新で壊れ得る
        // ため、依存箇所は本メソッド内に局所化する(NFR-03)。破損時はここだけ修正すればよい。

        // SDK 内部で参照される SessionState キー。SDK のバージョンアップで変わり得る。
        const string CopyrightAgreementSessionKey = "VRCSdkControlPanel.CopyrightAgreement.ContentList";
        const string CopyrightAgreementCode = "content.copyright.owned";
        const int CopyrightAgreementVersion = 1;

        /// <summary>実行開始時の一括確認およびサーバー同意に用いる同意文。</summary>
        public const string CopyrightAgreementText =
            "OK を押すことで、このコンテンツをアップロードするために必要な権利を保有しており、" +
            "第三者の法的権利・知的財産権を侵害しないことを表明します。";

        /// <summary>
        /// 指定アバターの著作権同意を事前に済ませ、ビルド中のモーダル表示を抑止する(FR-04 の無人化)。
        /// </summary>
        public static async Task EnsureCopyrightConsent(string blueprintId, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(blueprintId)) return;
            cancellationToken.ThrowIfCancellationRequested();

            // 1) ローカル: SessionState リストに登録してモーダルを抑止
            RegisterLocalCopyrightAgreement(blueprintId);

            // 2) サーバー: 未同意なら Public SDK API で同意を記録
            var check = await VRCApi.CheckContentUploadConsent(new VRCAgreementCheckRequest
            {
                AgreementCode = CopyrightAgreementCode,
                ContentId = blueprintId,
                Version = CopyrightAgreementVersion,
            });
            if (check.Agreed) return;

            cancellationToken.ThrowIfCancellationRequested();
            await VRCApi.ContentUploadConsent(new VRCAgreement
            {
                AgreementCode = CopyrightAgreementCode,
                AgreementFulltext = CopyrightAgreementText,
                ContentId = blueprintId,
                Version = CopyrightAgreementVersion,
            });
        }

        static void RegisterLocalCopyrightAgreement(string blueprintId)
        {
            var text = SessionState.GetString(CopyrightAgreementSessionKey, "");
            var list = string.IsNullOrEmpty(text)
                ? new List<string>()
                : text.Split(';').ToList();
            if (list.Contains(blueprintId)) return;
            list.Add(blueprintId);
            SessionState.SetString(CopyrightAgreementSessionKey, string.Join(";", list));
        }
    }
}
