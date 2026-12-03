using System.Collections;
using UnityEngine;
using UnityEngine.UI;

// Adapter cho các scene/prefab cũ đã serialize dữ liệu của Monologue.
[DefaultExecutionOrder(999)]
[RequireComponent(typeof(Collider2D))]
public class SleepCallMonologue : Monologue
{
    [Header("Sleep Call Specifics")]
    [SerializeField] private Image _blackOverlay;

    [Header("Auto Trigger Settings")]
    [Tooltip("Tự chạy sau khi load và các bước intro trong scene đã hoàn tất.")]
    public bool autoTriggerAfterLoad = true;

    private bool _ownsBackdrop;
    private bool _hasTriggered;

    protected override void Start()
    {
        isOneTimeOnly = true;
        if (_blackOverlay != null) _blackOverlay.enabled = false;
        base.Start();
        if (autoTriggerAfterLoad && isActiveAndEnabled) StartCoroutine(WaitAndAutoTrigger());
    }

    private IEnumerator WaitAndAutoTrigger()
    {
        yield return new WaitUntil(() => _hasTriggered ||
            (isActiveAndEnabled && SleepCall.SetupReady(gameObject.scene)));
        if (!_hasTriggered) OpenDialogOnTrigger();
    }

    protected override void StartDialogue()
    {
        if (_hasTriggered || !isActiveAndEnabled || !SleepCall.SetupReady(gameObject.scene)) return;
        _hasTriggered = true;
        _ownsBackdrop = true;
        SleepCall.OpenBackdrop(_blackOverlay, 1f);
        try
        {
            base.StartDialogue();
        }
        finally
        {
            if (_ownsBackdrop && !GameStateManager.IsDialogueActive)
            {
                _hasTriggered = false;
                ReleaseBackdrop(false);
            }
        }
    }

    public override void EndDialogue()
    {
        ReleaseBackdrop(true);
        base.EndDialogue();
    }

    protected override void OnDestroy()
    {
        ReleaseBackdrop(false);
        base.OnDestroy();
    }

    private void ReleaseBackdrop(bool showMapName)
    {
        if (!_ownsBackdrop) return;
        _ownsBackdrop = false;
        SleepCall.CloseBackdrop(_blackOverlay, showMapName);
    }

    public override bool CanInteract()
    {
        if (!isActiveAndEnabled || !SaveController.IsDataLoaded ||
            !string.IsNullOrEmpty(SaveController.pendingSceneName)) return false;
        return _ownsBackdrop || (!_hasTriggered && SleepCall.SetupReady(gameObject.scene));
    }
}
