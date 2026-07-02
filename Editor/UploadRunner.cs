using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using VRC.SDK3A.Editor;
using VRC.SDKBase.Editor.Api;
using Debug = UnityEngine.Debug;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace MachinegunUploader.Editor
{
    internal enum EntryRunState
    {
        Waiting = 0,
        Building = 1,
        Uploading = 2,
        Success = 3,
        Failed = 4,
        Skipped = 5,
    }

    /// <summary>エントリ 1 件分の実行結果(FR-12)。SessionState 保存のため JsonUtility でシリアライズ可能にする。</summary>
    [Serializable]
    internal sealed class EntryResult
    {
        public string prefabGuid;
        public string prefabName;
        public EntryRunState state;
        public string message;
        public double durationSeconds;
    }

    /// <summary>直近の実行結果一式。ウィンドウ再表示後の確認用(FR-12 任意機能)。</summary>
    [Serializable]
    internal sealed class ResultsSnapshot
    {
        public List<EntryResult> results = new List<EntryResult>();
        public string finishedAt = "";
    }

    /// <summary>
    /// チェック済みエントリをリスト順に 1 体ずつビルド&アップロードする実行エンジン(FR-04〜FR-07, FR-09)。
    /// </summary>
    internal sealed class UploadRunner
    {
        public const string LogPrefix = "[連続アバターアップローダー] ";

        internal sealed class RunTarget
        {
            public string Guid;
            public GameObject Prefab;
            /// <summary>事前バリデーションで問題があった場合のスキップ理由。null なら実行対象。</summary>
            public string SkipReason;
        }

        public bool IsRunning { get; private set; }
        public int Total { get; private set; }
        public int Finished { get; private set; }
        public string CurrentName { get; private set; } = "";
        public string CurrentPhase { get; private set; } = "";
        public DateTime StartedAt { get; private set; }
        public DateTime FinishedAt { get; private set; }
        public List<EntryResult> Results { get; } = new List<EntryResult>();

        /// <summary>実行中に取得できた「アップロード済みアバター名」のキャッシュ(blueprintId → 名前)。FR-02 の表示に使う。</summary>
        public static readonly Dictionary<string, string> KnownAvatarNames = new Dictionary<string, string>();

        public event Action Changed;

        CancellationTokenSource _cts;

        public void Cancel() => _cts?.Cancel();

        void Notify() => Changed?.Invoke();

        public async Task Run(IReadOnlyList<RunTarget> targets, bool stopOnFailure, float waitSeconds)
        {
            if (IsRunning) return;
            IsRunning = true;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            StartedAt = DateTime.Now;

            Results.Clear();
            foreach (var target in targets)
            {
                Results.Add(new EntryResult
                {
                    prefabGuid = target.Guid,
                    prefabName = target.Prefab != null ? target.Prefab.name : target.Guid,
                    state = target.SkipReason == null ? EntryRunState.Waiting : EntryRunState.Skipped,
                    message = target.SkipReason ?? "",
                });
            }
            Total = targets.Count(t => t.SkipReason == null);
            Finished = 0;
            Notify();

            try
            {
                if (!SdkBridge.TryGetBuilder(out var builder))
                {
                    var error = L.T("SDK ビルダーを取得できませんでした。SDK コントロールパネルを開いた状態で再実行してください。",
                                    "Could not get the SDK builder. Re-run with the SDK Control Panel open.");
                    foreach (var r in Results.Where(r => r.state == EntryRunState.Waiting))
                    {
                        r.state = EntryRunState.Failed;
                        r.message = error;
                    }
                    Debug.LogError(LogPrefix + error);
                    return;
                }

                bool stopped = false;
                for (int i = 0; i < targets.Count; i++)
                {
                    var target = targets[i];
                    var result = Results[i];
                    if (result.state == EntryRunState.Skipped) continue;

                    // 中断時・失敗停止時は以降のエントリをスキップ扱いにする(FR-06 / FR-07)
                    if (stopped || ct.IsCancellationRequested)
                    {
                        result.state = EntryRunState.Skipped;
                        result.message = ct.IsCancellationRequested
                            ? L.T("中断によりスキップ", "Skipped (cancelled)")
                            : L.T("失敗による全体停止のためスキップ", "Skipped (stopped after failure)");
                        continue;
                    }

                    await ProcessEntry(builder, target, result, ct);

                    if (result.state == EntryRunState.Failed && stopOnFailure) stopped = true;
                    Finished++;
                    Notify();

                    // エントリ間の待機(FR-09)
                    bool hasPending = !stopped && !ct.IsCancellationRequested &&
                                      Results.Skip(i + 1).Any(r => r.state == EntryRunState.Waiting);
                    if (hasPending && waitSeconds > 0f)
                    {
                        CurrentName = "";
                        CurrentPhase = L.T($"次のアバターまで {waitSeconds:0} 秒待機中…", $"Waiting {waitSeconds:0}s before next avatar…");
                        Notify();
                        try
                        {
                            await Task.Delay(TimeSpan.FromSeconds(waitSeconds), ct);
                        }
                        catch (OperationCanceledException)
                        {
                        }
                    }
                }
            }
            finally
            {
                IsRunning = false;
                FinishedAt = DateTime.Now;
                CurrentName = "";
                CurrentPhase = "";
                _cts.Dispose();
                _cts = null;
                LogSummary();
                Notify();
            }
        }

        async Task ProcessEntry(IVRCSdkAvatarBuilderApi builder, RunTarget target, EntryResult result, CancellationToken ct)
        {
            CurrentName = result.prefabName;
            CurrentPhase = L.T("ビルド中…", "Building…");
            result.state = EntryRunState.Building;
            Notify();

            var stopwatch = Stopwatch.StartNew();
            GameObject instance = null;
            try
            {
                // 非破壊フロー: prefab をシーンに一時展開し、処理後に必ず破棄する(FR-04 / NFR-02)
                instance = (GameObject)PrefabUtility.InstantiatePrefab(target.Prefab);
                instance.transform.position = Vector3.zero;
                instance.SetActive(true);

                var blueprintId = SdkBridge.GetBlueprintId(instance);
                if (string.IsNullOrEmpty(blueprintId))
                    throw new InvalidOperationException(L.T("Blueprint ID がありません", "No Blueprint ID"));

                var avatar = await SdkBridge.GetAvatar(blueprintId, ct);
                if (!string.IsNullOrEmpty(avatar.Name)) KnownAvatarNames[blueprintId] = avatar.Name;

                // 著作権同意を事前に済ませ、アバター毎のモーダルで処理が止まらないようにする(無人化)
                CurrentPhase = L.T("著作権同意を確認中…", "Confirming copyright agreement…");
                Notify();
                await SdkBridge.EnsureCopyrightConsent(blueprintId, ct);

                Debug.Log($"{LogPrefix}{result.prefabName} のビルド&アップロードを開始します (ID: {blueprintId})");
                await BuildAndUploadWithPhase(builder, instance, avatar, result, ct);

                result.state = EntryRunState.Success;
                result.message = "";
                Debug.Log($"{LogPrefix}{result.prefabName} のアップロードに成功しました");
            }
            catch (OperationCanceledException)
            {
                result.state = EntryRunState.Skipped;
                result.message = L.T("中断されました", "Cancelled");
                Debug.LogWarning($"{LogPrefix}{result.prefabName} は中断されました");
            }
            catch (Exception ex)
            {
                // 失敗理由(バリデーション / ビルド / 通信エラー等)をエントリごとに記録する(FR-07)
                result.state = EntryRunState.Failed;
                result.message = ex.Message;
                Debug.LogError($"{LogPrefix}{result.prefabName} のアップロードに失敗しました: {ex.Message}");
                Debug.LogException(ex);
            }
            finally
            {
                stopwatch.Stop();
                result.durationSeconds = stopwatch.Elapsed.TotalSeconds;
                if (instance != null) UnityEngine.Object.DestroyImmediate(instance);
            }
        }

        async Task BuildAndUploadWithPhase(IVRCSdkAvatarBuilderApi builder, GameObject instance, VRCAvatar avatar, EntryResult result, CancellationToken ct)
        {
            using (var pollCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var pollTask = PollPhaseAsync(builder, result, pollCts.Token);
                try
                {
                    await SdkBridge.BuildAndUpload(builder, instance, avatar, ct);
                }
                finally
                {
                    pollCts.Cancel();
                    try
                    {
                        await pollTask;
                    }
                    catch
                    {
                        // 進捗ポーリング側の例外は結果に影響させない
                    }
                }
            }
        }

        /// <summary>ビルド中 / アップロード中の工程表示を SDK の状態から更新する(FR-05)。</summary>
        async Task PollPhaseAsync(IVRCSdkAvatarBuilderApi builder, EntryResult result, CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var newState = SdkBridge.IsUploading(builder) ? EntryRunState.Uploading : EntryRunState.Building;
                    if (result.state != newState)
                    {
                        result.state = newState;
                        CurrentPhase = newState == EntryRunState.Uploading
                            ? L.T("アップロード中…", "Uploading…")
                            : L.T("ビルド中…", "Building…");
                        Notify();
                    }
                    await Task.Delay(200, ct);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        void LogSummary()
        {
            int success = Results.Count(r => r.state == EntryRunState.Success);
            int failed = Results.Count(r => r.state == EntryRunState.Failed);
            int skipped = Results.Count(r => r.state == EntryRunState.Skipped || r.state == EntryRunState.Waiting);
            Debug.Log(LogPrefix + L.T(
                $"完了: 成功 {success} 件 / 失敗 {failed} 件 / スキップ {skipped} 件",
                $"Done: {success} succeeded / {failed} failed / {skipped} skipped"));
            foreach (var r in Results)
            {
                var line = $"{LogPrefix}  {r.prefabName}: {StateLabel(r.state)} ({r.durationSeconds:0.0}s)";
                if (!string.IsNullOrEmpty(r.message)) line += $" — {r.message}";
                Debug.Log(line);
            }
        }

        public static string StateLabel(EntryRunState state) => state switch
        {
            EntryRunState.Waiting => L.T("待機", "Waiting"),
            EntryRunState.Building => L.T("ビルド中", "Building"),
            EntryRunState.Uploading => L.T("アップロード中", "Uploading"),
            EntryRunState.Success => L.T("成功", "Success"),
            EntryRunState.Failed => L.T("失敗", "Failed"),
            EntryRunState.Skipped => L.T("スキップ", "Skipped"),
            _ => state.ToString(),
        };
    }
}
