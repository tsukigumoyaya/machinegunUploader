using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace MachinegunUploader.Editor
{
    /// <summary>連続アバターアップローダーのメインウィンドウ(6 章 画面仕様)。</summary>
    internal sealed class MachinegunUploaderWindow : EditorWindow
    {
        const string LastSetPrefKey = "MachinegunUploader.LastSetGuid";
        const string SessionResultsKey = "MachinegunUploader.LastResults";

        static readonly UploadRunner s_runner = new UploadRunner();

        static string WindowTitle => L.T("連続アバターアップローダー", "Machinegun Uploader");

        [SerializeField] AvatarUploadSet _set;
        ReorderableList _list;
        Vector2 _scroll;
        bool _resultsFoldout = true;
        ResultsSnapshot _restored;

        [MenuItem("Tools/連続アバターアップローダー (Machinegun Uploader)")]
        public static MachinegunUploaderWindow OpenWindow()
        {
            var window = GetWindow<MachinegunUploaderWindow>();
            window.titleContent = new GUIContent(L.T("連続アップローダー", "Machinegun Uploader"));
            return window;
        }

        void OnEnable()
        {
            titleContent = new GUIContent(L.T("連続アップローダー", "Machinegun Uploader"));

            // 前回使用したアップロードセットを復元する
            if (_set == null)
            {
                var guid = EditorPrefs.GetString(LastSetPrefKey, "");
                if (!string.IsNullOrEmpty(guid))
                {
                    var path = AssetDatabase.GUIDToAssetPath(guid);
                    if (!string.IsNullOrEmpty(path))
                        _set = AssetDatabase.LoadAssetAtPath<AvatarUploadSet>(path);
                }
            }
            RebuildList();

            // 直近の実行結果を復元する(FR-12 任意機能)
            var json = SessionState.GetString(SessionResultsKey, "");
            if (!string.IsNullOrEmpty(json))
            {
                try
                {
                    _restored = JsonUtility.FromJson<ResultsSnapshot>(json);
                }
                catch
                {
                    _restored = null;
                }
            }

            s_runner.Changed += Repaint;
        }

        void OnDisable()
        {
            s_runner.Changed -= Repaint;
        }

        void Update()
        {
            // 経過時間表示のため実行中は再描画し続ける
            if (s_runner.IsRunning) Repaint();
        }

        void OnGUI()
        {
            DrawToolbar();

            if (_set == null)
            {
                EditorGUILayout.HelpBox(
                    L.T("アップロードセットを選択するか、[新規] ボタンから作成してください。",
                        "Select an upload set or create one with the [New] button."),
                    MessageType.Info);
                DrawResults();
                return;
            }

            // 実行中は誤操作防止のためリスト編集・設定変更を不可にする(FR-05)
            using (new EditorGUI.DisabledScope(s_runner.IsRunning))
            {
                DrawListToolbar();
                _scroll = EditorGUILayout.BeginScrollView(_scroll);
                _list?.DoLayoutList();
                EditorGUILayout.EndScrollView();
                DrawDropArea();
                DrawSettings();
            }

            DrawProgress();
            DrawRunButtons();
            DrawResults();
        }

        // ---- ツールバー(アップロードセット選択 / 言語) ----

        void DrawToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                using (new EditorGUI.DisabledScope(s_runner.IsRunning))
                {
                    GUILayout.Label(L.T("アップロードセット:", "Upload Set:"), GUILayout.Width(110f));
                    var newSet = (AvatarUploadSet)EditorGUILayout.ObjectField(_set, typeof(AvatarUploadSet), false, GUILayout.MinWidth(150f));
                    if (newSet != _set) SetCurrentSet(newSet);

                    if (GUILayout.Button(L.T("新規", "New"), EditorStyles.toolbarButton, GUILayout.Width(44f)))
                        CreateNewSet();

                    using (new EditorGUI.DisabledScope(_set == null))
                    {
                        if (GUILayout.Button(L.T("保存", "Save"), EditorStyles.toolbarButton, GUILayout.Width(44f)))
                        {
                            EditorUtility.SetDirty(_set);
                            AssetDatabase.SaveAssets();
                        }
                    }
                }

                GUILayout.FlexibleSpace();
                var lang = GUILayout.Toolbar(L.English ? 1 : 0, new[] { "日本語", "EN" }, EditorStyles.toolbarButton, GUILayout.Width(90f));
                L.English = lang == 1;
            }
        }

        void SetCurrentSet(AvatarUploadSet set)
        {
            _set = set;
            if (set != null)
            {
                var path = AssetDatabase.GetAssetPath(set);
                if (!string.IsNullOrEmpty(path))
                    EditorPrefs.SetString(LastSetPrefKey, AssetDatabase.AssetPathToGUID(path));
            }
            RebuildList();
        }

        bool CreateNewSet()
        {
            var path = EditorUtility.SaveFilePanelInProject(
                L.T("新規アップロードセット", "New Upload Set"),
                "AvatarUploadSet", "asset",
                L.T("アップロードセットの保存先を選択してください", "Choose where to save the upload set"));
            if (string.IsNullOrEmpty(path)) return false;

            var asset = CreateInstance<AvatarUploadSet>();
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();
            SetCurrentSet(asset);
            return true;
        }

        // ---- エントリ一覧(FR-01 / FR-02 / FR-03) ----

        void RebuildList()
        {
            if (_set == null)
            {
                _list = null;
                return;
            }
            _list = new ReorderableList(_set.entries, typeof(AvatarUploadEntry), true, false, true, true)
            {
                headerHeight = 2f,
                elementHeight = EditorGUIUtility.singleLineHeight + 6f,
                drawElementCallback = DrawEntry,
                onAddCallback = _ =>
                {
                    RecordSetUndo(L.T("エントリ追加", "Add Entry"));
                    _set.entries.Add(new AvatarUploadEntry { prefabGuid = "" });
                    MarkSetDirty();
                },
                onRemoveCallback = list =>
                {
                    RecordSetUndo(L.T("エントリ削除", "Remove Entry"));
                    _set.entries.RemoveAt(list.index);
                    MarkSetDirty();
                },
                onReorderCallback = _ => MarkSetDirty(),
            };
        }

        void DrawEntry(Rect rect, int index, bool isActive, bool isFocused)
        {
            if (_set == null || index < 0 || index >= _set.entries.Count) return;
            var entry = _set.entries[index];

            rect.y += 2f;
            float line = EditorGUIUtility.singleLineHeight;
            var toggleRect = new Rect(rect.x, rect.y, 18f, line);
            var statusRect = new Rect(rect.xMax - 110f, rect.y, 110f, line);
            var idRect = new Rect(statusRect.x - 150f, rect.y, 145f, line);
            var nameRect = new Rect(rect.x + 20f, rect.y, Mathf.Max(40f, idRect.x - rect.x - 24f), line);

            // チェックボックス(FR-03)
            var newSelected = GUI.Toggle(toggleRect, entry.selected, GUIContent.none);
            if (newSelected != entry.selected)
            {
                RecordSetUndo(L.T("チェック変更", "Toggle Check"));
                entry.selected = newSelected;
                MarkSetDirty();
            }

            var prefab = entry.LoadPrefab();
            if (prefab != null)
            {
                // prefab 名クリックで Project ビューをハイライト(FR-02)
                if (GUI.Button(nameRect, prefab.name, EditorStyles.label))
                    EditorGUIUtility.PingObject(prefab);

                var blueprintId = SdkBridge.GetBlueprintId(prefab);
                if (string.IsNullOrEmpty(blueprintId))
                {
                    GUI.Label(idRect, L.T("ID なし ⚠", "No ID ⚠"), EditorStyles.miniLabel);
                }
                else
                {
                    var label = UploadRunner.KnownAvatarNames.TryGetValue(blueprintId, out var avatarName)
                        ? avatarName
                        : Truncate(blueprintId, 18);
                    GUI.Label(idRect, new GUIContent(label, blueprintId), EditorStyles.miniLabel);
                }
            }
            else
            {
                // 未設定 / Missing のエントリはオブジェクトフィールドで割り当てられるようにする
                var picked = (GameObject)EditorGUI.ObjectField(nameRect, null, typeof(GameObject), false);
                if (picked != null) AssignPrefabToEntry(entry, picked);
                GUI.Label(idRect, string.IsNullOrEmpty(entry.prefabGuid)
                    ? L.T("未設定", "Not set")
                    : L.T("Missing ⚠", "Missing ⚠"), EditorStyles.miniLabel);
            }

            // 状態アイコン(FR-02)
            var result = FindDisplayResult(entry.prefabGuid);
            GUI.Label(statusRect, result != null ? StatusText(result.state) : "－", EditorStyles.miniLabel);
        }

        void AssignPrefabToEntry(AvatarUploadEntry entry, GameObject prefab)
        {
            var error = ValidateAddable(prefab);
            if (error != null)
            {
                EditorUtility.DisplayDialog(WindowTitle, $"{prefab.name}: {error}", "OK");
                return;
            }
            RecordSetUndo(L.T("prefab 割り当て", "Assign Prefab"));
            entry.prefabGuid = GuidOf(prefab);
            MarkSetDirty();
        }

        /// <summary>登録可能かを検査し、不可なら理由を返す(FR-01)。</summary>
        string ValidateAddable(GameObject prefab)
        {
            if (prefab == null || !EditorUtility.IsPersistent(prefab))
                return L.T("prefab アセットではありません(シーン上のオブジェクトは登録できません)", "Not a prefab asset (scene objects cannot be registered)");
            if (!SdkBridge.HasAvatarDescriptor(prefab))
                return L.T("VRCAvatarDescriptor がありません", "No VRCAvatarDescriptor");
            var guid = GuidOf(prefab);
            if (_set.entries.Any(e => e.prefabGuid == guid))
                return L.T("すでに登録されています", "Already registered");
            return null;
        }

        static string GuidOf(GameObject prefab)
            => AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(prefab));

        /// <summary>prefab 群を一括登録する。ドラッグ&ドロップ / 右クリックメニューから使用(FR-01)。</summary>
        public void AddPrefabs(IEnumerable<GameObject> objects)
        {
            if (_set == null)
            {
                var create = EditorUtility.DisplayDialog(WindowTitle,
                    L.T("アップロードセットが選択されていません。新規作成しますか?", "No upload set is selected. Create a new one?"),
                    L.T("新規作成", "Create"), L.T("キャンセル", "Cancel"));
                if (!create || !CreateNewSet()) return;
            }

            int added = 0;
            var rejected = new List<string>();
            RecordSetUndo(L.T("prefab 追加", "Add Prefabs"));
            foreach (var go in objects)
            {
                if (go == null) continue;
                var error = ValidateAddable(go);
                if (error != null)
                {
                    rejected.Add($"{go.name}: {error}");
                    continue;
                }
                _set.entries.Add(new AvatarUploadEntry { prefabGuid = GuidOf(go), selected = true });
                added++;
            }
            if (added > 0) MarkSetDirty();

            // 登録できなかったものは警告として一覧表示する(FR-01)
            if (rejected.Count > 0)
            {
                EditorUtility.DisplayDialog(WindowTitle,
                    L.T($"{added} 件を登録しました。以下は登録できませんでした:\n\n", $"Added {added}. The following could not be added:\n\n")
                    + string.Join("\n", rejected),
                    "OK");
            }
            Repaint();
        }

        void DrawListToolbar()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(L.T("すべてチェック", "Check All"), GUILayout.Width(110f)))
                    SetAllSelected(true);
                if (GUILayout.Button(L.T("すべて外す", "Uncheck All"), GUILayout.Width(110f)))
                    SetAllSelected(false);
                if (GUILayout.Button(L.T("全削除", "Remove All"), GUILayout.Width(80f)) &&
                    EditorUtility.DisplayDialog(WindowTitle,
                        L.T("登録済みのエントリをすべて削除しますか?", "Remove all entries?"),
                        L.T("削除", "Remove"), L.T("キャンセル", "Cancel")))
                {
                    RecordSetUndo(L.T("全削除", "Remove All"));
                    _set.entries.Clear();
                    MarkSetDirty();
                }
                GUILayout.FlexibleSpace();
                int checkedCount = _set.entries.Count(e => e.selected);
                GUILayout.Label(L.T($"登録数: {_set.entries.Count} 体 / チェック: {checkedCount} 体",
                                    $"Entries: {_set.entries.Count} / Checked: {checkedCount}"));
            }
        }

        void SetAllSelected(bool selected)
        {
            RecordSetUndo(L.T("チェック一括変更", "Toggle All"));
            foreach (var entry in _set.entries) entry.selected = selected;
            MarkSetDirty();
        }

        void DrawDropArea()
        {
            var rect = GUILayoutUtility.GetRect(0f, 32f, GUILayout.ExpandWidth(true));
            rect.x += 4f;
            rect.width -= 8f;
            GUI.Box(rect, L.T("prefab をここにドラッグ&ドロップで追加", "Drag & drop prefabs here to add"), EditorStyles.helpBox);

            var evt = Event.current;
            if ((evt.type == EventType.DragUpdated || evt.type == EventType.DragPerform) && rect.Contains(evt.mousePosition))
            {
                DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
                if (evt.type == EventType.DragPerform)
                {
                    DragAndDrop.AcceptDrag();
                    AddPrefabs(DragAndDrop.objectReferences.OfType<GameObject>());
                }
                evt.Use();
            }
        }

        // ---- 設定(FR-07 / FR-09 / FR-11) ----

        void DrawSettings()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                GUILayout.Label(L.T("失敗時:", "On failure:"), GUILayout.Width(56f));
                var options = new[] { L.T("次のアバターへ続行", "Continue to next"), L.T("全体を停止", "Stop all") };
                int mode = EditorGUILayout.Popup(_set.stopOnFailure ? 1 : 0, options, GUILayout.Width(150f));

                GUILayout.Space(16f);
                GUILayout.Label(L.T("待機時間", "Interval"), GUILayout.Width(56f));
                float wait = EditorGUILayout.FloatField(_set.waitSeconds, GUILayout.Width(40f));
                GUILayout.Label(L.T("秒", "sec"));
                GUILayout.FlexibleSpace();

                if (EditorGUI.EndChangeCheck())
                {
                    RecordSetUndo(L.T("設定変更", "Change Settings"));
                    _set.stopOnFailure = mode == 1;
                    _set.waitSeconds = Mathf.Clamp(wait, 0f, 300f);
                    MarkSetDirty();
                }
            }
        }

        // ---- 進捗 / 実行(FR-04 / FR-05 / FR-06) ----

        void DrawProgress()
        {
            if (!s_runner.IsRunning) return;

            EditorGUILayout.Space(4f);
            var rect = GUILayoutUtility.GetRect(0f, 18f, GUILayout.ExpandWidth(true));
            rect.x += 4f;
            rect.width -= 8f;
            float fraction = s_runner.Total > 0 ? (float)s_runner.Finished / s_runner.Total : 0f;
            var elapsed = DateTime.Now - s_runner.StartedAt;
            EditorGUI.ProgressBar(rect, fraction,
                L.T($"{s_runner.Finished} / {s_runner.Total} 体   経過 {elapsed:mm\\:ss}",
                    $"{s_runner.Finished} / {s_runner.Total}   elapsed {elapsed:mm\\:ss}"));

            var current = string.IsNullOrEmpty(s_runner.CurrentName)
                ? s_runner.CurrentPhase
                : $"{s_runner.CurrentName}: {s_runner.CurrentPhase}";
            EditorGUILayout.LabelField(L.T("現在:", "Now:"), current);
        }

        void DrawRunButtons()
        {
            EditorGUILayout.Space(4f);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(s_runner.IsRunning || _set == null))
                {
                    if (GUILayout.Button(L.T("アップロード開始", "Start Upload"), GUILayout.Height(28f), GUILayout.Width(160f)))
                        StartUpload();
                }
                using (new EditorGUI.DisabledScope(!s_runner.IsRunning))
                {
                    if (GUILayout.Button(L.T("中断", "Cancel"), GUILayout.Height(28f), GUILayout.Width(80f)))
                        s_runner.Cancel();
                }
                GUILayout.FlexibleSpace();
            }
            EditorGUILayout.Space(4f);
        }

        async void StartUpload()
        {
            if (_set == null || s_runner.IsRunning) return;

            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorUtility.DisplayDialog(WindowTitle,
                    L.T("再生モード中は実行できません。", "Cannot run while in Play Mode."), "OK");
                return;
            }

            var checkedEntries = _set.entries.Where(e => e.selected).ToList();
            if (checkedEntries.Count == 0)
            {
                EditorUtility.DisplayDialog(WindowTitle,
                    L.T("チェックされたエントリがありません。", "No entries are checked."), "OK");
                return;
            }

            // SDK コントロールパネルを開き、ビルダーとログイン状態を確認する(FR-08 / 制約 1)
            var builderReady = await SdkBridge.WaitForBuilderAsync(10000);
            if (!builderReady)
            {
                EditorUtility.DisplayDialog(WindowTitle,
                    L.T("VRChat SDK のビルダーを取得できませんでした。SDK コントロールパネルが正しく開けているか確認してください。",
                        "Could not get the VRChat SDK builder. Make sure the SDK Control Panel opens correctly."), "OK");
                return;
            }
            if (!SdkBridge.IsLoggedIn)
            {
                EditorUtility.DisplayDialog(WindowTitle,
                    L.T("VRChat アカウントにログインしていません。SDK コントロールパネルからログインしてください。",
                        "Not logged in. Log in from the SDK Control Panel."), "OK");
                return;
            }

            // 事前バリデーション(FR-08)
            var targets = new List<UploadRunner.RunTarget>();
            var issues = new List<string>();
            foreach (var entry in checkedEntries)
            {
                var prefab = entry.LoadPrefab();
                var reason = Preflight.CheckEntry(prefab);
                if (reason != null)
                    issues.Add($"・{(prefab != null ? prefab.name : L.T("(Missing)", "(Missing)"))}: {reason}");
                targets.Add(new UploadRunner.RunTarget { Guid = entry.prefabGuid, Prefab = prefab, SkipReason = reason });
            }

            if (issues.Count > 0)
            {
                var shown = string.Join("\n", issues.Take(15));
                if (issues.Count > 15)
                    shown += "\n" + L.T($"…ほか {issues.Count - 15} 件", $"…and {issues.Count - 15} more");
                var proceed = EditorUtility.DisplayDialog(WindowTitle,
                    L.T($"以下の {issues.Count} 件に問題があります。\n\n{shown}\n\n問題のあるエントリをスキップして続行しますか?",
                        $"{issues.Count} entries have problems.\n\n{shown}\n\nSkip them and continue?"),
                    L.T("スキップして続行", "Skip & Continue"), L.T("中止", "Abort"));
                if (!proceed) return;
            }

            if (targets.All(t => t.SkipReason != null))
            {
                EditorUtility.DisplayDialog(WindowTitle,
                    L.T("アップロード可能なエントリがありません。", "No uploadable entries."), "OK");
                return;
            }

            // 著作権同意の一括確認(FR-04 無人化)。
            // SDK 3.8 以降はアバター毎に同意モーダルが出るが、ここで一度だけ確認し、
            // 以降は SdkBridge.EnsureCopyrightConsent が各アバターの同意を自動で済ませる。
            int uploadCount = targets.Count(t => t.SkipReason == null);
            var certified = EditorUtility.DisplayDialog(
                L.T("著作権の確認", "Copyright Ownership Agreement"),
                L.T($"これから {uploadCount} 体をアップロードします。\n\n{SdkBridge.CopyrightAgreementText}\n\n" +
                    "同意すると、以降はアバター毎の確認なしで連続アップロードします。",
                    $"About to upload {uploadCount} avatar(s).\n\n{SdkBridge.CopyrightAgreementText}\n\n" +
                    "By agreeing, uploads proceed continuously without a per-avatar prompt."),
                L.T("同意してアップロード", "Agree & Upload"), L.T("中止", "Abort"));
            if (!certified) return;

            await s_runner.Run(targets, _set.stopOnFailure, _set.waitSeconds);

            // 直近の実行結果を保存し、ウィンドウを閉じても確認できるようにする(FR-12)
            var snapshot = new ResultsSnapshot
            {
                results = new List<EntryResult>(s_runner.Results),
                finishedAt = s_runner.FinishedAt.ToString("yyyy-MM-dd HH:mm:ss"),
            };
            SessionState.SetString(SessionResultsKey, JsonUtility.ToJson(snapshot));
            _restored = snapshot;
            Repaint();
        }

        // ---- 結果表示(FR-12) ----

        IReadOnlyList<EntryResult> CurrentResults()
        {
            if (s_runner.Results.Count > 0) return s_runner.Results;
            return _restored?.results;
        }

        EntryResult FindDisplayResult(string prefabGuid)
        {
            if (string.IsNullOrEmpty(prefabGuid)) return null;
            var results = CurrentResults();
            return results?.FirstOrDefault(r => r.prefabGuid == prefabGuid);
        }

        void DrawResults()
        {
            if (s_runner.IsRunning) return;
            var results = CurrentResults();
            if (results == null || results.Count == 0) return;

            int success = results.Count(r => r.state == EntryRunState.Success);
            int failed = results.Count(r => r.state == EntryRunState.Failed);
            int skipped = results.Count(r => r.state == EntryRunState.Skipped || r.state == EntryRunState.Waiting);

            EditorGUILayout.Space(2f);
            _resultsFoldout = EditorGUILayout.Foldout(_resultsFoldout,
                L.T($"前回の結果: 成功 {success} 件 / 失敗 {failed} 件 / スキップ {skipped} 件",
                    $"Last run: {success} succeeded / {failed} failed / {skipped} skipped"),
                true);
            if (!_resultsFoldout) return;

            using (new EditorGUI.IndentLevelScope())
            {
                foreach (var r in results)
                {
                    var text = $"{StatusText(r.state)}  {r.prefabName}";
                    if (r.durationSeconds > 0) text += $"  ({r.durationSeconds:0.0}s)";
                    if (!string.IsNullOrEmpty(r.message)) text += $" — {r.message}";
                    EditorGUILayout.LabelField(text);
                }
                if (_restored != null && !string.IsNullOrEmpty(_restored.finishedAt) && ReferenceEquals(results, _restored.results))
                    EditorGUILayout.LabelField(L.T($"実行日時: {_restored.finishedAt}", $"Finished at: {_restored.finishedAt}"), EditorStyles.miniLabel);
            }
        }

        static string StatusText(EntryRunState state)
        {
            var symbol = state switch
            {
                EntryRunState.Waiting => "－",
                EntryRunState.Building => "▶",
                EntryRunState.Uploading => "▲",
                EntryRunState.Success => "✔",
                EntryRunState.Failed => "✖",
                EntryRunState.Skipped => "⚠",
                _ => "?",
            };
            return $"{symbol} {UploadRunner.StateLabel(state)}";
        }

        static string Truncate(string value, int maxLength)
            => value.Length > maxLength ? value.Substring(0, maxLength - 1) + "…" : value;

        void RecordSetUndo(string action) => Undo.RecordObject(_set, action);

        void MarkSetDirty() => EditorUtility.SetDirty(_set);
    }
}
