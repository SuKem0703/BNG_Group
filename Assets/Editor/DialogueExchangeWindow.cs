using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

public sealed class DialogueExchangeWindow : EditorWindow
{
    [Serializable]
    public sealed class Pack
    {
        public int schemaVersion = 2;
        public Entry[] entries;
    }
    [Serializable]
    public sealed class Line
    {
        public string speaker, text, emotion, raw;
        public bool auto, end, useRaw;
    }
    [Serializable]
    public sealed class Entry
    {
        public string id, kind, scene, trigger, presentation, questId, questRef, npcName, portraitRef;
        public bool once, bindQuest, clearPortrait;
        public float typingSpeed = .05f, autoProgressDelay = 1.5f;
        public Line[] lines;
        public int questInProgressIndex, questCompletedIndex, noMoreQuestsIndex;
        public DialogueChoice[] choices;
        public bool hideWhenNotStarted, hideWhenInProgress, hideWhenCompleted, hideWhenHandedIn;
        public bool triggerOnEnter_NotStarted, triggerOnEnter_InProgress, triggerOnEnter_Completed, triggerOnEnter_NoMoreQuests;
        public bool autoGiveQuestOnEnd, triggerQuestAtEnd, handleQuestAtEnd;
    }
    private sealed class Plan
    {
        public Entry e;
        public string path;
        public BaseDialogueData existing;
        public Quest quest;
        public Sprite portrait;
        public string[] lines;
    }
    private string root = "Assets/CKM/Story/ChapterI/PartI/Dialogues";
    private string sourcePath = "";
    private bool allowUnlinkedQuest;
    private string status = "Chọn JSON và kiểm tra trước khi import.";
    private Vector2 scroll;

    [MenuItem("Tools/CKM/Dialogue Exchange")]
    private static void Open() => GetWindow<DialogueExchangeWindow>("Dialogue Exchange");

    private void OnGUI()
    {
        scroll = EditorGUILayout.BeginScrollView(scroll);
        EditorGUILayout.LabelField("CKM | Dialogue Exchange", EditorStyles.boldLabel);
        root = EditorGUILayout.TextField("Asset output folder", root);
        using (new EditorGUILayout.HorizontalScope())
        {
            sourcePath = EditorGUILayout.TextField("Source JSON", sourcePath);
            if (GUILayout.Button("Browse", GUILayout.Width(75)))
            {
                var p = EditorUtility.OpenFilePanel("Dialogue JSON", "", "json");
                if (!string.IsNullOrEmpty(p)) sourcePath = p;
            }
        }
        allowUnlinkedQuest = EditorGUILayout.ToggleLeft("Allow missing Quest references (draft only)", allowUnlinkedQuest);
        EditorGUILayout.HelpBox("Schema 2: NPC lines contain only NPC text; Elric replies use DialogueChoice. Empty NPC slots can host a reply. Subtitle, emotion, scene and trigger are metadata only. No runtime changes or scene wiring.", MessageType.Info);
        if (GUILayout.Button("Validate JSON")) Run(false);
        if (GUILayout.Button("Import / update assets")) Run(true);
        EditorGUILayout.Space();
        if (GUILayout.Button("Export selected dialogue assets / folders")) Export();
        EditorGUILayout.HelpBox("Export preserves runtime fields and stable Unity object references. Keep Source JSON selected to retain authoring metadata for matching asset IDs.", MessageType.Info);
        EditorGUILayout.SelectableLabel(status, EditorStyles.wordWrappedLabel, GUILayout.MinHeight(80), GUILayout.ExpandHeight(true));
        EditorGUILayout.EndScrollView();
    }

    private Pack ReadPack()
    {
        if (!File.Exists(sourcePath)) throw new InvalidOperationException("Select an existing JSON file.");
        var pack = JsonUtility.FromJson<Pack>(File.ReadAllText(sourcePath));
        if (pack == null || pack.schemaVersion != 2 || pack.entries == null || pack.entries.Length == 0)
            throw new InvalidOperationException("Expected schemaVersion=2. Do not re-import the old speaker-prefix pack.");
        return pack;
    }
    private static string Encode(Line l) => l.useRaw ? (l.raw ?? "") : (l.text ?? "");
    private static string ObjectRef(UnityEngine.Object obj)
        => obj ? GlobalObjectId.GetGlobalObjectIdSlow(obj).ToString() : "";
    private static T Resolve<T>(string reference) where T : UnityEngine.Object
    {
        if (string.IsNullOrWhiteSpace(reference)) return null;
        if (GlobalObjectId.TryParse(reference, out var id))
            return GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as T;
        // Also accept a project-relative asset path (main asset or first matching subasset).
        var matches = AssetDatabase.LoadAllAssetsAtPath(reference).OfType<T>().ToArray();
        if (matches.Length > 1) throw new InvalidOperationException("Ambiguous object path: " + reference + ". Use GlobalObjectId.");
        return matches.FirstOrDefault();
    }
    private static string QuestKey(Quest q)
    {
        if (!q) return "";
        var prop = new SerializedObject(q).FindProperty("questID");
        if (prop == null) return "";
        if (prop.propertyType == SerializedPropertyType.String) return prop.stringValue;
        if (prop.propertyType == SerializedPropertyType.Integer) return prop.longValue.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return "";
    }
    private static Dictionary<string, List<Quest>> QuestIndex()
    {
        var map = new Dictionary<string, List<Quest>>(StringComparer.Ordinal);
        foreach (var guid in AssetDatabase.FindAssets("t:Quest"))
        {
            var q = AssetDatabase.LoadAssetAtPath<Quest>(AssetDatabase.GUIDToAssetPath(guid));
            var key = QuestKey(q);
            if (string.IsNullOrEmpty(key)) continue;
            if (!map.TryGetValue(key, out var list)) map[key] = list = new List<Quest>();
            list.Add(q);
        }
        return map;
    }
    private static void CheckRoot(string path)
    {
        if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/", StringComparison.Ordinal) ||
            path.Split('/').Any(s => string.IsNullOrWhiteSpace(s) || s == "." || s == ".." || s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) || path.Contains("\\"))
            throw new InvalidOperationException("Output must be a valid folder under Assets/.");
        var parts = path.Split('/'); string current = "Assets";
        for (int i = 1; i < parts.Length; i++)
        {
            current += "/" + parts[i];
            if (!AssetDatabase.IsValidFolder(current) && AssetDatabase.LoadMainAssetAtPath(current))
                throw new InvalidOperationException("Folder path conflicts with an asset: " + current);
        }
    }
    private static void EnsureFolder(string path)
    {
        var parts = path.Split('/'); string current = "Assets";
        for (int i = 1; i < parts.Length; i++)
        {
            string next = current + "/" + parts[i];
            if (!AssetDatabase.IsValidFolder(next) && string.IsNullOrEmpty(AssetDatabase.CreateFolder(current, parts[i])))
                throw new IOException("Cannot create folder: " + next);
            current = next;
        }
    }
    private static void CheckIndex(int index, int size, string name)
    {
        if (index < 0 || index >= size) throw new InvalidOperationException(name + " outside line array: " + index);
    }
    private static void CheckChoices(Entry e)
    {
        foreach (var c in e.choices ?? Array.Empty<DialogueChoice>())
        {
            if (c == null) throw new InvalidOperationException(e.id + ": null choice.");
            CheckIndex(c.dialogueIndex, e.lines.Length, e.id + " choice dialogueIndex");
            int n = c.choices?.Length ?? 0;
            if (n == 0 && (c.nextDialogueIndexes?.Length ?? 0) == 0 && (c.endDialogues?.Length ?? 0) == 0 &&
                (c.specialActions?.Length ?? 0) == 0 && (c.specialTargetNames?.Length ?? 0) == 0 && (c.giveQuest?.Length ?? 0) == 0) continue;
            if (n == 0 || c.nextDialogueIndexes?.Length != n || c.endDialogues?.Length != n ||
                c.specialActions?.Length != n || c.specialTargetNames?.Length != n || c.giveQuest?.Length != n)
                throw new InvalidOperationException(e.id + ": choice parallel arrays must match choices length.");
            for (int j = 0; j < n; j++)
            {
                if (!c.endDialogues[j]) CheckIndex(c.nextDialogueIndexes[j], e.lines.Length, e.id + " nextDialogueIndexes");
                if (!Enum.IsDefined(typeof(SpecialActionType), c.specialActions[j])) throw new InvalidOperationException(e.id + ": invalid special action.");
            }
        }
    }
    private List<Plan> Validate(Pack pack, List<string> warnings)
    {
        CheckRoot(root);
        var questIndex = QuestIndex();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plans = new List<Plan>();
        foreach (var e in pack.entries)
        {
            if (e == null || string.IsNullOrEmpty(e.id) || !Regex.IsMatch(e.id, @"^[A-Za-z0-9_-]+$") || !ids.Add(e.id))
                throw new InvalidOperationException("Invalid or duplicate asset ID: " + e?.id);
            if (e.kind != "NPC" && e.kind != "Monologue") throw new InvalidOperationException(e.id + ": unknown kind.");
            if (e.lines == null || e.lines.Length == 0 || e.lines.Any(l => l == null)) throw new InvalidOperationException(e.id + ": empty/null lines.");
            if (e.typingSpeed < 0 || e.autoProgressDelay < 0 || float.IsNaN(e.typingSpeed) || float.IsNaN(e.autoProgressDelay) || float.IsInfinity(e.typingSpeed) || float.IsInfinity(e.autoProgressDelay)) throw new InvalidOperationException(e.id + ": invalid timing.");
            CheckIndex(e.questInProgressIndex, e.lines.Length, e.id + " questInProgressIndex");
            CheckIndex(e.questCompletedIndex, e.lines.Length, e.id + " questCompletedIndex");
            CheckIndex(e.noMoreQuestsIndex, e.lines.Length, e.id + " noMoreQuestsIndex");
            if (e.kind == "NPC") CheckChoices(e);
            else if (e.choices != null && e.choices.Length > 0) throw new InvalidOperationException(e.id + ": MonologueData cannot store choices.");
            string path = root + "/" + e.id + ".asset";
            var main = AssetDatabase.LoadMainAssetAtPath(path);
            var existing = main as BaseDialogueData;
            if (main && (!existing || (e.kind == "NPC" ? !(existing is NPCDialogueData) : !(existing is MonologueData))))
                throw new InvalidOperationException("Type conflict: " + path);
            Quest q = null;
            if (e.bindQuest)
            {
                if (!string.IsNullOrWhiteSpace(e.questRef)) q = Resolve<Quest>(e.questRef);
                else if (!string.IsNullOrEmpty(e.questId) && questIndex.TryGetValue(e.questId, out var matches))
                {
                    if (matches.Count != 1) throw new InvalidOperationException(e.id + ": duplicate Quest ID " + e.questId);
                    q = matches[0];
                }
                if (!q)
                {
                    string msg = e.id + ": missing Quest " + e.questId + " / " + e.questRef;
                    if (!allowUnlinkedQuest) throw new InvalidOperationException(msg + ". Create Quest asset or set questRef; draft mode is optional.");
                    warnings.Add(msg + " (will be unlinked)");
                }
            }
            Sprite portrait = null;
            if (e.kind == "NPC")
            {
                if (!string.IsNullOrWhiteSpace(e.portraitRef))
                {
                    portrait = Resolve<Sprite>(e.portraitRef);
                    if (!portrait) throw new InvalidOperationException(e.id + ": missing portrait reference " + e.portraitRef);
                }
                else if (!e.clearPortrait && existing is NPCDialogueData old) portrait = old.npcPortrait;
                if (!portrait) warnings.Add(e.id + ": NPC portrait is not assigned.");
            }
            if (e.kind == "NPC" && e.lines.Any(l => !l.useRaw && l.speaker == "Elric"))
                throw new InvalidOperationException(e.id + ": Elric replies must be in DialogueChoice, not NPC lines.");
            var lines = e.lines.Select(Encode).ToArray();
            for (int i = 0; i < lines.Length; i++)
            {
                if (!string.IsNullOrWhiteSpace(lines[i])) continue;
                if (e.kind != "NPC" || !(e.choices ?? Array.Empty<DialogueChoice>()).Any(c => c.dialogueIndex == i && (c.choices?.Length ?? 0) > 0))
                    warnings.Add(e.id + ": blank line without a choice at index " + i);
            }
            plans.Add(new Plan { e = e, path = path, existing = existing, quest = q, portrait = portrait, lines = lines });
        }
        return plans;
    }
    private void Run(bool import)
    {
        try
        {
            root = root.Trim().TrimEnd('/');
            var pack = ReadPack(); var warnings = new List<string>(); var plans = Validate(pack, warnings);
            string report = $"Validated {plans.Count} assets: {plans.Count(p => !p.existing)} new, {plans.Count(p => p.existing)} updates.\n" + string.Join("\n", warnings);
            status = report; Debug.Log("[CKM Dialogue] " + report);
            if (!import) return;
            if (!EditorUtility.DisplayDialog("Import dialogue data", report + "\n\nUpdate in place (preserve GUIDs). Existing dialogue fields are overwritten. Verify dialogue indices and Quest references first.", "Import", "Cancel")) return;
            EnsureFolder(root);
            int done = 0;
            // No StartAssetEditing: each operation completes before the next; Undo for existing assets.
            try
            {
                foreach (var plan in plans)
                {
                    var asset = plan.existing;
                    bool create = !asset;
                    if (create) asset = plan.e.kind == "NPC" ? (BaseDialogueData)ScriptableObject.CreateInstance<NPCDialogueData>() : ScriptableObject.CreateInstance<MonologueData>();
                    else Undo.RecordObject(asset, "Import CKM dialogue");
                    Apply(asset, plan);
                    if (create) { asset.name = plan.e.id; AssetDatabase.CreateAsset(asset, plan.path); }
                    EditorUtility.SetDirty(asset); done++;
                }
            }
            finally { AssetDatabase.SaveAssets(); }
            status = $"Imported {done}/{plans.Count}.\n" + report;
            Debug.Log("[CKM Dialogue] " + status);
        }
        catch (Exception ex) { status = ex.Message + "\nIf an error occurred during writing, earlier assets may already have changed. Check version control."; Debug.LogException(ex); }
    }
    private static void Apply(BaseDialogueData a, Plan plan)
    {
        var e = plan.e;
        a.typingSpeed = e.typingSpeed; a.autoProgressDelay = e.autoProgressDelay;
        a.dialogueLines = plan.lines;
        a.autoProgressLines = e.lines.Select(l => l.auto).ToArray();
        a.endDialogueLines = e.lines.Select(l => l.end).ToArray();
        a.quest = plan.quest; a.questInProgressIndex = e.questInProgressIndex;
        a.questCompletedIndex = e.questCompletedIndex; a.noMoreQuestsIndex = e.noMoreQuestsIndex;
        if (a is NPCDialogueData n)
        {
            n.npcName = e.npcName; n.npcPortrait = plan.portrait; n.choices = e.choices ?? Array.Empty<DialogueChoice>();
            n.hideWhenNotStarted = e.hideWhenNotStarted; n.hideWhenInProgress = e.hideWhenInProgress;
            n.hideWhenCompleted = e.hideWhenCompleted; n.hideWhenHandedIn = e.hideWhenHandedIn;
            n.triggerOnEnter_NotStarted = e.triggerOnEnter_NotStarted; n.triggerOnEnter_InProgress = e.triggerOnEnter_InProgress;
            n.triggerOnEnter_Completed = e.triggerOnEnter_Completed; n.triggerOnEnter_NoMoreQuests = e.triggerOnEnter_NoMoreQuests;
            n.autoGiveQuestOnEnd = e.autoGiveQuestOnEnd;
        }
        else if (a is MonologueData m) { m.triggerQuestAtEnd = e.triggerQuestAtEnd; m.handleQuestAtEnd = e.handleQuestAtEnd; }
    }
    private static Entry Snapshot(BaseDialogueData a, Pack baseline, Entry previous, List<string> warnings)
    {
        var e = new Entry
        {
            id = a.name,
            kind = a is NPCDialogueData ? "NPC" : "Monologue",
            typingSpeed = a.typingSpeed,
            autoProgressDelay = a.autoProgressDelay,
            bindQuest = a.quest != null,
            questId = QuestKey(a.quest),
            questRef = ObjectRef(a.quest),
            questInProgressIndex = a.questInProgressIndex,
            questCompletedIndex = a.questCompletedIndex,
            noMoreQuestsIndex = a.noMoreQuestsIndex,
            scene = previous?.scene,
            trigger = previous?.trigger,
            presentation = previous?.presentation ?? "Dialogue",
            once = previous?.once ?? false
        };
        if (!a.quest && previous != null) { e.questId = previous.questId; e.bindQuest = previous.bindQuest; e.questRef = previous.questRef; }
        if (a is NPCDialogueData n)
        {
            e.npcName = n.npcName; e.portraitRef = ObjectRef(n.npcPortrait); e.clearPortrait = !n.npcPortrait;
            e.choices = n.choices ?? Array.Empty<DialogueChoice>();
            e.hideWhenNotStarted = n.hideWhenNotStarted; e.hideWhenInProgress = n.hideWhenInProgress;
            e.hideWhenCompleted = n.hideWhenCompleted; e.hideWhenHandedIn = n.hideWhenHandedIn;
            e.triggerOnEnter_NotStarted = n.triggerOnEnter_NotStarted; e.triggerOnEnter_InProgress = n.triggerOnEnter_InProgress;
            e.triggerOnEnter_Completed = n.triggerOnEnter_Completed; e.triggerOnEnter_NoMoreQuests = n.triggerOnEnter_NoMoreQuests;
            e.autoGiveQuestOnEnd = n.autoGiveQuestOnEnd;
        }
        else if (a is MonologueData m) { e.triggerQuestAtEnd = m.triggerQuestAtEnd; e.handleQuestAtEnd = m.handleQuestAtEnd; }
        var texts = a.dialogueLines ?? Array.Empty<string>();
        if (a.autoProgressLines?.Length != texts.Length || a.endDialogueLines?.Length != texts.Length)
            warnings.Add(a.name + ": missing/extra line flags normalized to line count (missing=false).");
        e.lines = new Line[texts.Length];
        for (int i = 0; i < texts.Length; i++)
        {
            var old = previous?.lines != null && i < previous.lines.Length ? previous.lines[i] : null;
            bool match = old != null && Encode(old) == texts[i];
            var l = match ? new Line { speaker = old.speaker, text = old.text, emotion = old.emotion, raw = old.raw, useRaw = old.useRaw }
                : new Line { useRaw = true, raw = texts[i] ?? "" };
            l.auto = a.autoProgressLines != null && i < a.autoProgressLines.Length && a.autoProgressLines[i];
            l.end = a.endDialogueLines != null && i < a.endDialogueLines.Length && a.endDialogueLines[i];
            if (old != null && !match) warnings.Add(a.name + $" line {i}: changed; exported raw without speaker/emotion metadata.");
            e.lines[i] = l;
        }
        return e;
    }
    private void Export()
    {
        try
        {
            var selected = new HashSet<BaseDialogueData>();
            foreach (var obj in Selection.objects)
            {
                if (obj is NPCDialogueData || obj is MonologueData) selected.Add((BaseDialogueData)obj);
                string path = AssetDatabase.GetAssetPath(obj);
                if (!AssetDatabase.IsValidFolder(path)) continue;
                foreach (string type in new[] { "NPCDialogueData", "MonologueData" })
                    foreach (var guid in AssetDatabase.FindAssets("t:" + type, new[] { path }))
                    {
                        var a = AssetDatabase.LoadAssetAtPath<BaseDialogueData>(AssetDatabase.GUIDToAssetPath(guid));
                        if (a is NPCDialogueData || a is MonologueData) selected.Add(a);
                    }
            }
            if (selected.Count == 0) throw new InvalidOperationException("Select dialogue assets or folders in Project first.");
            if (selected.GroupBy(a => a.name, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1)) throw new InvalidOperationException("Duplicate asset names in selection; export separately or rename.");
            Pack baseline = File.Exists(sourcePath) ? ReadPack() : new Pack { entries = Array.Empty<Entry>() };
            var prior = baseline.entries.ToDictionary(e => e.id, StringComparer.Ordinal);
            var warnings = new List<string>();
            var result = new Pack
            {
                schemaVersion = 2,
                entries = selected.OrderBy(a => a.name).Select(a => Snapshot(a, baseline, prior.TryGetValue(a.name, out var e) ? e : null, warnings)).ToArray()
            };
            string output = EditorUtility.SaveFilePanel("Export dialogue JSON", "", "CKM_Dialogues", "json");
            if (string.IsNullOrEmpty(output)) return;
            File.WriteAllText(output, JsonUtility.ToJson(result, true), new System.Text.UTF8Encoding(false));
            status = $"Exported {result.entries.Length} assets to {output}.\n" + string.Join("\n", warnings);
            Debug.Log("[CKM Dialogue] " + status);
        }
        catch (Exception ex) { status = ex.Message; Debug.LogException(ex); }
    }
}
