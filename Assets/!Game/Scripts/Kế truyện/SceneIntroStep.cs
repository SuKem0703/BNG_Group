using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

public abstract class SceneIntroStep : MonoBehaviour
{
    public enum Phase { Chapter, StoryScroll, CameraPan, SleepCall }

    private static readonly HashSet<SceneIntroStep> enabledSteps = new HashSet<SceneIntroStep>();
    private static int loadingSteps;
    private bool started;
    private bool ownsLoading;

    protected abstract Phase IntroPhase { get; }
    protected virtual bool IsPending => true;
    protected abstract void BeginStep();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetSteps()
    {
        enabledSteps.Clear();
        loadingSteps = 0;
    }

    protected virtual void OnEnable()
    {
        enabledSteps.Add(this);
        if (started) BeginStep();
    }

    protected void Start()
    {
        started = true;
        BeginStep();
    }

    protected virtual void OnDisable()
    {
        enabledSteps.Remove(this);
        StopAllCoroutines();
        EndStepLoading();
    }

    public static bool HasEarlierStep(Scene scene, Phase next)
    {
        foreach (var step in enabledSteps)
        {
            if (step != null && step.gameObject.scene == scene &&
                step.IntroPhase < next && step.IsPending)
                return true;
        }
        return false;
    }

    protected void BeginStepLoading()
    {
        if (ownsLoading) return;
        ownsLoading = true;
        if (++loadingSteps == 1) GameStateManager.StartLoading();
    }

    protected void EndStepLoading()
    {
        if (!ownsLoading) return;
        ownsLoading = false;
        if (--loadingSteps == 0) GameStateManager.EndLoading();
    }
}
