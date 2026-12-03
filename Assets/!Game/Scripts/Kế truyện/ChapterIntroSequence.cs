using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.SceneManagement;
using System.Collections;

public class ChapterIntroSequence : SceneIntroStep
{
    [Header("Display")]
    public Image backgroundImage;
    public TextMeshProUGUI monologueText;

    [Header("Settings")]
    public float fadeDuration = 1f;
    public float displayDuration = 2.5f;

    [Header("Audio")]
    public AudioClip introAudioClip;

    [Header("Content")]
    [TextArea(2, 5)]
    public string[] monologueLines;

    [Header("Scene Logic")]
    public string sceneToLoad;
    [Tooltip("ID để lưu trạng thái đã xem. NẾU TRỐNG sẽ tự sinh theo tọa độ.")]
    public string uniqueID;

    private string finalID;

    private bool ownsMapLock;
    protected override Phase IntroPhase => Phase.Chapter;

    protected override void OnEnable()
    {
        ownsMapLock = !AreaController.isGlobalCutsceneMode;
        if (ownsMapLock) AreaController.isGlobalCutsceneMode = true;
        base.OnEnable();
    }

    protected override void BeginStep()
    {
        if (!string.IsNullOrEmpty(uniqueID)) finalID = uniqueID;
        else finalID = GenerateDeterministicID();

        if (monologueText != null) SetAlpha(monologueText, 0);

        if (backgroundImage != null) SetAlpha(backgroundImage, 1);

        if (!string.IsNullOrEmpty(sceneToLoad))
        {
            StartCoroutine(PlaySequence());
        }
        else
        {
            if (!SaveController.IsDataLoaded)
                SaveController.OnDataLoaded += HandleDataLoaded;
            else
                HandleDataLoaded();
        }
    }

    protected override void OnDisable()
    {
        SaveController.OnDataLoaded -= HandleDataLoaded;
        base.OnDisable();
        ReleaseMapLock(false);
    }

    private void HandleDataLoaded()
    {
        SaveController.OnDataLoaded -= HandleDataLoaded;

        var save = SaveController.Instance;
        if (save != null && save.IsCollected(SceneManager.GetActiveScene().name, finalID))
        {
            ReleaseMapLock(true);
            Destroy(gameObject);
        }
        else
        {
            StartCoroutine(PlaySequence());
        }
    }

    IEnumerator PlaySequence()
    {
        BeginStepLoading();

        if (introAudioClip != null)
            StartCoroutine(TryPlayIntroBGM());
        else
            SoundEffectManager.StopBGM();

        if (monologueText != null) SetAlpha(monologueText, 0);
        if (backgroundImage != null) SetAlpha(backgroundImage, 1);

        for (int i = 0; monologueLines != null && i < monologueLines.Length; i++)
        {
            if (monologueText != null) monologueText.text = monologueLines[i];

            yield return StartCoroutine(FadeUI(monologueText, 0, 1, fadeDuration));
            yield return new WaitForSecondsRealtime(displayDuration);
            yield return StartCoroutine(FadeUI(monologueText, 1, 0, fadeDuration));
        }

        if (backgroundImage != null) SetAlpha(backgroundImage, 0);

        yield return StartCoroutine(SmoothExit());
    }

    private IEnumerator TryPlayIntroBGM()
    {
        float timeout = 2f;
        float elapsed = 0f;

        while (elapsed < timeout)
        {
            var mgr = FindFirstObjectByType<SoundEffectManager>();
            if (mgr != null)
            {
                SoundEffectManager.PlayBGM(introAudioClip, false);
                yield return new WaitForSecondsRealtime(0.1f);

                var srcs = mgr.GetComponents<AudioSource>();
                foreach (var s in srcs)
                {
                    if (s != null && s.isPlaying && s.clip == introAudioClip)
                    {
                        Debug.Log($"ChapterIntroSequence: Intro BGM started: {introAudioClip.name}");
                        yield break;
                    }
                }

                yield return new WaitForSecondsRealtime(0.1f);
                elapsed += 0.2f;
                continue;
            }

            yield return null;
            elapsed += Time.unscaledDeltaTime;
        }

        Debug.LogWarning("ChapterIntroSequence: Không thể phát Intro BGM (SoundEffectManager chưa sẵn sàng).");
        yield break;
    }

    IEnumerator SmoothExit()
    {
        if (monologueText != null) SetAlpha(monologueText, 0);
        if (backgroundImage != null) SetAlpha(backgroundImage, 0);

        EndStepLoading();
        ReleaseMapLock(string.IsNullOrEmpty(sceneToLoad));
        SaveDataLogic();

        yield return null;

        if (!string.IsNullOrEmpty(sceneToLoad))
            SceneManager.LoadScene(sceneToLoad);
        else
            Destroy(gameObject);
    }

    IEnumerator FadeUI(Graphic uiElement, float fromAlpha, float toAlpha, float duration)
    {
        if (uiElement == null) yield break;

        float elapsed = 0f;
        SetAlpha(uiElement, fromAlpha);

        while (elapsed < duration)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / duration);
            SetAlpha(uiElement, Mathf.Lerp(fromAlpha, toAlpha, t));

            if (toAlpha == 0 && uiElement.color.a < 0.01f) break;

            yield return null;
        }
        SetAlpha(uiElement, toAlpha);
    }

    private void SetAlpha(Graphic uiElement, float alpha)
    {
        if (uiElement == null) return;
        Color c = uiElement.color;
        c.a = alpha;
        uiElement.color = c;
    }

    private void SaveDataLogic()
    {
        if (!string.IsNullOrEmpty(finalID))
        {
            var save = SaveController.Instance;
            if (save != null)
            {
                save.MarkCollected(SceneManager.GetActiveScene().name, finalID);
                save.TriggerAutoSave();
            }
        }
    }

    private void ReleaseMapLock(bool activateArea)
    {
        if (!ownsMapLock) return;
        ownsMapLock = false;
        AreaController.isGlobalCutsceneMode = false;
        if (activateArea && AreaController.currentArea != null)
        {
            AreaController.currentArea.ActivateArea();
        }
    }

    private string GenerateDeterministicID()
    {
        var p = transform.position;
        return $"{SceneManager.GetActiveScene().name}_Chapter_{Mathf.RoundToInt(p.x * 100)}_{Mathf.RoundToInt(p.y * 100)}";
    }
}