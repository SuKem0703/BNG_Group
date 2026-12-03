using System.Collections;
using Unity.Cinemachine;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

public enum PanTriggerMode
{
    PlayOnFirstLoad,
    ManualOnly
}

public class CameraPanIntro : SceneIntroStep
{
    [Header("Settings")]
    public PanTriggerMode triggerMode = PanTriggerMode.PlayOnFirstLoad;
    public float focusDuration = 2.0f;
    public float blendDuration = 2.0f;

    [Header("Save Logic")]
    public string introID;
    private string finalID;

    private static CameraPanIntro currentPan;
    private bool checkedFirstLoad;
    private bool isPlaying;
    private bool saveWhenFinished;
    private CinemachineCamera activeCamera;
    private Transform originalTarget;
    private GameObject dummyTarget;

    protected override Phase IntroPhase => Phase.CameraPan;
    protected override bool IsPending => isPlaying ||
        (triggerMode == PanTriggerMode.PlayOnFirstLoad && !checkedFirstLoad);

    protected override void BeginStep()
    {
        finalID = !string.IsNullOrEmpty(introID) ? introID : GenerateDeterministicID();

        if (triggerMode == PanTriggerMode.PlayOnFirstLoad)
        {
            if (SaveController.IsDataLoaded) HandleLoaded();
            else SaveController.OnDataLoaded += HandleLoaded;
        }
    }

    protected override void OnDisable()
    {
        SaveController.OnDataLoaded -= HandleLoaded;
        base.OnDisable();
        RestoreCamera();
        isPlaying = false;
        saveWhenFinished = false;
        checkedFirstLoad = false;
    }

    private void HandleLoaded()
    {
        SaveController.OnDataLoaded -= HandleLoaded;
        checkedFirstLoad = true;

        var save = SaveController.Instance;
        if (save != null && !save.IsCollected(SceneManager.GetActiveScene().name, finalID))
            RequestPan(true);
    }

    public void TriggerManualPan()
    {
        if (isActiveAndEnabled) RequestPan(false);
    }

    private void RequestPan(bool markAsSaved)
    {
        if (markAsSaved) saveWhenFinished = true;
        if (isPlaying) return;
        isPlaying = true;
        StartCoroutine(PlayIntroSequence());
    }

    private IEnumerator PlayIntroSequence()
    {
        try
        {
            while (HasEarlierStep(gameObject.scene, IntroPhase) || GameStateManager.IsDialogueActive ||
                   (currentPan != null && currentPan != this))
                yield return null;

            var manager = NetworkManager.Singleton;
            if (manager == null || !manager.IsClient) yield break;

            var player = manager.LocalClient?.PlayerObject;
            activeCamera = FindFirstObjectByType<CinemachineCamera>();
            if (player == null || activeCamera == null)
            {
                Debug.LogWarning("[CameraPanIntro] Thiếu player local hoặc CinemachineCamera. Bỏ qua lượt lia.", this);
                yield break;
            }

            currentPan = this;
            BeginStepLoading();
            originalTarget = activeCamera.Target.TrackingTarget;
            Vector3 start = originalTarget != null ? originalTarget.position : player.transform.position;
            Vector3 focus = transform.position;

            dummyTarget = new GameObject("DummyPanTarget");
            dummyTarget.transform.position = start;
            activeCamera.Target.TrackingTarget = dummyTarget.transform;

            for (float t = 0f; t < blendDuration; t += Time.unscaledDeltaTime)
            {
                dummyTarget.transform.position = Vector3.Lerp(start, focus, t / blendDuration);
                yield return null;
            }
            dummyTarget.transform.position = focus;
            yield return new WaitForSecondsRealtime(focusDuration);

            for (float t = 0f; t < blendDuration; t += Time.unscaledDeltaTime)
            {
                Vector3 target = originalTarget != null ? originalTarget.position :
                    (player != null ? player.transform.position : start);
                dummyTarget.transform.position = Vector3.Lerp(focus, target, t / blendDuration);
                yield return null;
            }

            var save = SaveController.Instance;
            if (saveWhenFinished && save != null)
            {
                save.MarkCollected(SceneManager.GetActiveScene().name, finalID);
                save.TriggerAutoSave();
            }
        }
        finally
        {
            RestoreCamera();
            EndStepLoading();
            isPlaying = false;
            saveWhenFinished = false;
        }
    }

    private void RestoreCamera()
    {
        if (currentPan == this) currentPan = null;
        if (dummyTarget != null)
        {
            if (activeCamera != null && activeCamera.Target.TrackingTarget == dummyTarget.transform)
                activeCamera.Target.TrackingTarget = originalTarget;
            Destroy(dummyTarget);
        }
        dummyTarget = null;
        originalTarget = null;
        activeCamera = null;
    }

    private string GenerateDeterministicID()
    {
        var p = transform.position;
        return $"{SceneManager.GetActiveScene().name}_CamPan_{Mathf.RoundToInt(p.x * 100)}_{Mathf.RoundToInt(p.y * 100)}";
    }
}
