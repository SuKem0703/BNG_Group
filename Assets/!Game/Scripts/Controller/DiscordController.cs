using System;
using UnityEngine;
using UnityEngine.SceneManagement;
#if CKM_DISCORD_SOCIAL_SDK && !UNITY_SERVER && (UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR))
using Discord.Sdk;
#endif

/// <summary>Client-only Rich Presence. No dependency on gameplay or Discord authentication.</summary>
[DisallowMultipleComponent]
public sealed class DiscordController : MonoBehaviour
{
    public static DiscordController Instance { get; private set; }

    [Header("Discord")]
    [SerializeField] private bool enableRichPresence = true;
    [SerializeField] private bool enableInEditor = false;
    [SerializeField] private string applicationId = "1576987661917360268";
    [SerializeField] private string largeImageKey = "embedded_cover";
    [SerializeField] private string largeImageText = "CKM - Prologue Demo";
    [SerializeField] private bool logUpdates = false;

    [Header("Refresh")]
    [SerializeField, Min(5f)] private float updateInterval = 60f;
    [SerializeField] private string menuState = "Main Menu";
    [SerializeField] private string loadingState = "Loading character";
    [SerializeField] private string unknownMapState = "Lục địa Elaria";
    [SerializeField] private bool useSceneNameFallback = false;

    private const double MinRequestSpacing = 5.0;
    private ulong sessionStartTimestamp;
    private double nextRefreshTime;
    private double lastRequestTime = double.NegativeInfinity;
    private bool inGameplay;
    private string activeProfileId;
    private Func<int> liveLevelProvider;
    private readonly ProfileRepository profileRepository = new ProfileRepository();
    private bool failureLogged;

#if CKM_DISCORD_SOCIAL_SDK && !UNITY_SERVER && (UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR))
    private Client client;
#endif

    public float UpdateInterval
    {
        get => updateInterval;
        set
        {
            updateInterval = Mathf.Max(5f, value);
            RequestRefresh();
        }
    }

    private bool CanPublish
    {
        get
        {
#if CKM_DISCORD_SOCIAL_SDK && !UNITY_SERVER && (UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR))
            return enableRichPresence && (!Application.isEditor || enableInEditor);
#else
            return false;
#endif
        }
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(this);
            return;
        }

        Instance = this;
        // Lifetime is owned by the persistent CoreManagers root.
        sessionStartTimestamp = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }

    private void OnEnable()
    {
        if (Instance != this) return;

        if (!enableRichPresence)
        {
            if (logUpdates) Debug.Log("[Discord] Rich Presence disabled in Inspector.");
            return;
        }
#if !CKM_DISCORD_SOCIAL_SDK
        Debug.LogWarning("[Discord] CKM_DISCORD_SOCIAL_SDK is not defined. Install the Social SDK and add the scripting define symbol.");
#elif UNITY_SERVER || !(UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR))
        if (logUpdates) Debug.Log("[Discord] Rich Presence is disabled on this platform.");
#else
        if (Application.isEditor && !enableInEditor)
        {
            if (logUpdates) Debug.Log("[Discord] Enable In Editor is disabled.");
            return;
        }
        if (logUpdates) Debug.Log("[Discord] Rich Presence enabled; scheduling initial update.");
        RequestRefresh();
#endif
    }

    private void Update()
    {
        if (Instance != this || !CanPublish) return;

        double now = Time.realtimeSinceStartupAsDouble;
        if (now < nextRefreshTime) return;

        nextRefreshTime = now + Mathf.Max(5f, updateInterval);
        lastRequestTime = now;
        PublishPresence();
    }

    /// <summary>Call once after the selected local profile has loaded, not on every map change.</summary>
    public void BeginGameplay(Func<int> getLiveLevel = null)
    {
        inGameplay = true;
        activeProfileId = DatabaseManager.Instance != null
            ? DatabaseManager.Instance.GetActiveProfileId() : null;
        liveLevelProvider = getLiveLevel;
        RequestRefresh();
    }

    /// <summary>Call when returning to character selection or Main Menu.</summary>
    public void ReturnToMainMenu()
    {
        inGameplay = false;
        activeProfileId = null;
        liveLevelProvider = null;
        RequestRefresh();
    }

    /// <summary>Optional runtime source; may be rebound if the local player is recreated.</summary>
    public void SetLiveLevelProvider(Func<int> getLiveLevel)
    {
        liveLevelProvider = getLiveLevel;
    }

    /// <summary>Requests an early refresh, coalesced with a five-second minimum spacing.</summary>
    public void RequestRefresh()
    {
        nextRefreshTime = Math.Max(Time.realtimeSinceStartupAsDouble,
            lastRequestTime + MinRequestSpacing);
    }

    public void SetPresenceEnabled(bool value)
    {
        enableRichPresence = value;
        if (value) RequestRefresh();
        else ClearPresence();
    }

    private void GetPresenceText(out string details, out string state)
    {
        details = menuState;
        state = "";
        if (!inGameplay) return;

        details = loadingState;
        state = GetCurrentMapName();
        if (DatabaseManager.Instance == null) return;

        if (string.IsNullOrWhiteSpace(activeProfileId))
            activeProfileId = DatabaseManager.Instance.GetActiveProfileId();
        if (string.IsNullOrWhiteSpace(activeProfileId)) return;

        ProfileEntity profile = profileRepository.GetProfile(activeProfileId);
        if (profile == null) return;

        int level = profile.Level;
        if (liveLevelProvider != null)
        {
            try
            {
                int liveLevel = liveLevelProvider();
                if (liveLevel > 0) level = liveLevel;
            }
            catch (Exception)
            {
                // A local player may have been destroyed during scene loading.
                // Use the saved level until the runtime source is available again.
            }
        }

        details = $"Lv. {level} · {profile.PlayerName}";
    }

    private string GetCurrentMapName()
    {
        AreaController area = AreaController.currentArea;
        if (area != null && !string.IsNullOrWhiteSpace(area.mapName))
            return area.mapName;

        if (useSceneNameFallback)
        {
            Scene scene = SceneManager.GetActiveScene();
            if (scene.IsValid() && !string.IsNullOrWhiteSpace(scene.name))
                return scene.name;
        }
        return unknownMapState;
    }

    private void PublishPresence()
    {
#if CKM_DISCORD_SOCIAL_SDK && !UNITY_SERVER && (UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR))
        try
        {
            if (client == null)
            {
                if (!ulong.TryParse(applicationId, out ulong id) || id == 0)
                {
                    ReportFailure("Invalid Discord Application ID.");
                    return;
                }
                client = new Client();
                client.SetApplicationId(id);
                if (logUpdates)
                {
                    client.AddLogCallback((message, severity) =>
                        Debug.Log($"[Discord SDK] {severity}: {message}"), LoggingSeverity.Error);
                    Debug.Log($"[Discord] Client initialized. Application ID: {id}");
                }
            }

            GetPresenceText(out string details, out string state);
            var activity = new Activity();
            activity.SetType(ActivityTypes.Playing);
            activity.SetDetails(details);
            if (!string.IsNullOrWhiteSpace(state)) activity.SetState(state);

            var timestamps = new ActivityTimestamps();
            timestamps.SetStart(sessionStartTimestamp);
            activity.SetTimestamps(timestamps);

            if (!string.IsNullOrWhiteSpace(largeImageKey))
            {
                var assets = new ActivityAssets();
                assets.SetLargeImage(largeImageKey);
                if (!string.IsNullOrWhiteSpace(largeImageText))
                    assets.SetLargeText(largeImageText);
                activity.SetAssets(assets);
            }

            // RPC via local Discord desktop client. No Connect() / OAuth needed.
            if (logUpdates) Debug.Log($"[Discord] Sending Rich Presence: {details} | {state}");
            client.UpdateRichPresence(activity, result =>
            {
                if (this == null || Instance != this || !isActiveAndEnabled || !CanPublish) return;
                if (result.Successful())
                {
                    failureLogged = false;
                    if (logUpdates) Debug.Log($"[Discord] Rich Presence updated: {details} | {state}");
                }
                else
                    ReportFailure(result.Error().ToString());
            });
        }
        catch (Exception ex)
        {
            ReportFailure(ex.ToString());
        }
#endif
    }

    private void ReportFailure(string message)
    {
        if (failureLogged) return;
        failureLogged = true;
        Debug.LogWarning($"[Discord] Rich Presence unavailable: {message}");
    }

    private void ClearPresence()
    {
#if CKM_DISCORD_SOCIAL_SDK && !UNITY_SERVER && (UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR))
        if (client == null) return;
        try { client.ClearRichPresence(); }
        catch (Exception ex) { ReportFailure(ex.Message); }
#endif
    }

    private void OnDisable()
    {
        if (Instance == this) ClearPresence();
    }

    private void OnDestroy()
    {
        if (Instance != this) return;
#if CKM_DISCORD_SOCIAL_SDK && !UNITY_SERVER && (UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR))
        if (client != null)
        {
            try
            {
                if ((object)client is IDisposable disposable) disposable.Dispose();
            }
            catch (Exception ex) { ReportFailure(ex.Message); }
            client = null;
        }
#endif
        Instance = null;
    }
}
