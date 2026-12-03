using System.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

[DisallowMultipleComponent]
public class SleepCall : MonoBehaviour
{
    [Header("Nội dung")]
    [SerializeField] private BaseDialogueData dialogue;
    [SerializeField] private Image blackOverlay;
    [Range(0f, 1f)][SerializeField] private float backgroundOpacity = 1f;

    [Header("Kích hoạt một lần cho mỗi profile")]
    [Tooltip("Bật: tự chạy khi scene sẵn sàng. Tắt: chạm trigger hoặc gọi Play().")]
    [SerializeField] private bool autoTriggerAfterLoad = true;
    [Tooltip("Để trống sẽ dùng tên asset hội thoại. Đặt ID cố định khi tái sử dụng cùng asset trong một scene.")]
    [SerializeField] private string saveID;
    [SerializeField] private UnityEvent onCompleted = new UnityEvent();

    private enum State { Idle, Waiting, Playing, Completed }
    private State state;
    private uint session;

    private void Awake()
    {
        if (blackOverlay != null) blackOverlay.enabled = false;
    }

    private void OnEnable()
    {
        if (autoTriggerAfterLoad) Play();
    }

    private void OnDisable()
    {
        ++session;
        StopAllCoroutines();
        if (state == State.Playing) CloseBackdrop(blackOverlay, false);
        if (state != State.Completed) state = State.Idle;
    }

    private void OnTriggerEnter2D(Collider2D other)
    {
        if (autoTriggerAfterLoad || state != State.Idle) return;

        var network = NetworkManager.Singleton;
        if (network != null && network.IsListening)
        {
            var player = network.IsClient ? network.LocalClient?.PlayerObject : null;
            if (player != null && other.transform.IsChildOf(player.transform)) Play();
            return;
        }

        if (other.GetComponentInParent<PlayerCore>() != null) Play();
    }

    // Có thể gọi từ UnityEvent mà không cần Collider2D.
    public void Play()
    {
        if (!isActiveAndEnabled || state != State.Idle) return;
        if (dialogue == null || dialogue.dialogueLines == null || dialogue.dialogueLines.Length == 0)
        {
            Debug.LogWarning("[SleepCall] Cần một asset hội thoại hoặc độc thoại có nội dung.", this);
            return;
        }

        state = State.Waiting;
        StartCoroutine(WaitAndPlay());
    }

    internal static bool SetupReady(Scene scene)
    {
        return scene.isLoaded && SaveController.Instance != null && SaveController.IsDataLoaded &&
            string.IsNullOrEmpty(SaveController.pendingSceneName) &&
            DialogueController.instance != null &&
            !SceneIntroStep.HasEarlierStep(scene, SceneIntroStep.Phase.SleepCall) &&
            !AreaController.isGlobalCutsceneMode && !GameStateManager.IsDialogueActive &&
            !PauseController.IsGamePause && GameStateManager.CanProcessInput();
    }

    private IEnumerator WaitAndPlay()
    {
        // WaitUntil cho các component chạy Awake/Start trước lần kiểm tra đầu.
        while (state == State.Waiting)
        {
            yield return new WaitUntil(() => SetupReady(gameObject.scene));

            var save = SaveController.Instance;
            string sceneName = gameObject.scene.name;
            string id = string.IsNullOrWhiteSpace(saveID) ? dialogue.name : saveID.Trim();
            if (save.IsCollected(sceneName, id))
            {
                state = State.Completed;
                yield break;
            }

            OpenDialogue(save, sceneName, id);
            if (state != State.Playing) yield break;
            yield return null;
            if (state != State.Playing || GameStateManager.IsDialogueActive) yield break;

            // UI chưa nhận lượt thoại. Giữ yêu cầu chờ, bao gồm yêu cầu từ trigger.
            CloseBackdrop(blackOverlay, false);
            state = State.Waiting;
            yield return new WaitForSecondsRealtime(0.25f);
        }
    }

    private void OpenDialogue(SaveController save, string sceneName, string id)
    {
        const string playerName = "Elric";
        Sprite playerPortrait = LoadResourceManager.Instance?.ElricPortrait;
        var npc = dialogue as NPCDialogueData;
        if (npc != null) ResolveChoiceTargets(npc);

        uint current = ++session;
        state = State.Playing;
        OpenBackdrop(blackOverlay, backgroundOpacity);
        try
        {
            DialogueController.instance.StartDialogue(dialogue, 0, playerName, playerPortrait,
                npc != null ? npc.npcName : playerName, npc != null ? npc.npcPortrait : playerPortrait,
                () => Finish(current, save, sceneName, id));
        }
        catch
        {
            if (state == State.Playing && current == session)
            {
                state = State.Idle;
                CloseBackdrop(blackOverlay, false);
            }
            throw;
        }
    }

    private static void ResolveChoiceTargets(NPCDialogueData data)
    {
        if (data.choices == null) return;
        foreach (var choice in data.choices)
        {
            if (choice == null || choice.specialActions == null || choice.specialTargetNames == null) continue;
            var names = choice.specialTargetNames;
            choice.specialTargets = new Object[names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                if (!string.IsNullOrEmpty(names[i]))
                    choice.specialTargets[i] = GameObject.Find(names[i]);
            }
        }
    }

    private void Finish(uint current, SaveController save, string sceneName, string id)
    {
        if (this == null || current != session || state != State.Playing) return;
        state = State.Completed;
        CloseBackdrop(blackOverlay, true);
        if (save != null && save == SaveController.Instance)
        {
            save.MarkCollected(sceneName, id);
            save.TriggerAutoSave();
        }
        onCompleted.Invoke();
    }

    internal static void OpenBackdrop(Image overlay, float opacity)
    {
        AreaController.isGlobalCutsceneMode = true;
        if (overlay == null) return;
        overlay.color = new Color(0f, 0f, 0f, opacity);
        overlay.raycastTarget = false;
        overlay.enabled = true;
        overlay.gameObject.SetActive(true);
    }

    internal static void CloseBackdrop(Image overlay, bool showMapName)
    {
        if (overlay != null) overlay.enabled = false;
        AreaController.isGlobalCutsceneMode = false;
        if (showMapName && AreaController.currentArea != null)
            AreaController.currentArea.ShowMapNameUI();
    }
}
