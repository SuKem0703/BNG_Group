using System.Net;
using System.Net.Sockets;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;
using UnityEngine.SceneManagement;

[RequireComponent(typeof(UnityTransport))]
public class NetworkPortConfig : MonoBehaviour
{
    private UnityTransport transport;
    private string pendingHostScene;

    private void Awake()
    {
        transport = GetComponent<UnityTransport>();
    }

    public static ushort GetAvailableUdpPort()
    {
        using (Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
        {
            socket.Bind(new IPEndPoint(IPAddress.Any, 0));
            return (ushort)((IPEndPoint)socket.LocalEndPoint).Port;
        }
    }

    // Preserve the existing public method for UnityEvent / other callers.
    public void StartHostWithDynamicPort()
    {
        TryStartHostWithDynamicPort();
    }

    public bool TryStartHostWithDynamicPort()
    {
        var manager = NetworkManager.Singleton;
        if (manager == null || manager.gameObject != gameObject)
        {
            Debug.LogError("[Network] NetworkPortConfig không nằm trên NetworkManager Singleton.", this);
            return false;
        }

        if (manager.IsListening)
            return manager.IsHost;

        if (transport == null)
        {
            Debug.LogError("[Network] Không tìm thấy UnityTransport!", this);
            return false;
        }

        try
        {
            ushort dynamicPort = GetAvailableUdpPort();
            transport.SetConnectionData("127.0.0.1", dynamicPort, "0.0.0.0");
            Debug.Log($"[Network] StartHost BEFORE: scene={SceneManager.GetActiveScene().name}, port={dynamicPort}", this);

            bool started = manager.StartHost();
            Debug.Log($"[Network] StartHost AFTER: result={started}, listening={manager.IsListening}, host={manager.IsHost}, server={manager.IsServer}, client={manager.IsClient}", this);
            if (!started)
                Debug.LogError("[Network] StartHost thất bại. Kiểm tra Exception phía trên.", this);
            return started;
        }
        catch (System.Exception ex)
        {
            Debug.LogException(ex, this);
            return false;
        }
    }

    public bool LoadSceneAndStartHost(string sceneName)
    {
        var manager = NetworkManager.Singleton;
        if (manager == null || manager.gameObject != gameObject || manager.IsListening ||
            !string.IsNullOrEmpty(pendingHostScene))
            return false;

        if (string.IsNullOrEmpty(sceneName) || !Application.CanStreamedLevelBeLoaded(sceneName))
        {
            Debug.LogError($"[Network] Scene không hợp lệ: {sceneName}", this);
            return false;
        }

        pendingHostScene = sceneName;
        SceneManager.sceneLoaded += HandleInitialGameplaySceneLoaded;

        try
        {
            Debug.Log($"[Network] Loading initial gameplay scene: {sceneName}", this);
            var operation = SceneManager.LoadSceneAsync(sceneName, LoadSceneMode.Single);
            if (operation != null) return true;
        }
        catch (System.Exception ex)
        {
            Debug.LogException(ex, this);
        }

        ClearPendingHostScene();
        return false;
    }

    private void HandleInitialGameplaySceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (mode != LoadSceneMode.Single || scene.name != pendingHostScene)
            return;

        ClearPendingHostScene();
        Debug.Log($"[Network] sceneLoaded: {scene.name}. Starting Host before scene Start().", this);
        if (!TryStartHostWithDynamicPort())
            Debug.LogError("[Network] Không thể khởi động Host cho Scene gameplay. SaveController sẽ chưa thể nạp dữ liệu.", this);
    }

    private void ClearPendingHostScene()
    {
        SceneManager.sceneLoaded -= HandleInitialGameplaySceneLoaded;
        pendingHostScene = null;
    }

    private void OnDestroy()
    {
        ClearPendingHostScene();
    }

    public void JoinGameAsClient(string ipAddress, ushort hostPort)
    {
        if (transport != null)
        {
            transport.SetConnectionData(ipAddress, hostPort);
            NetworkManager.Singleton.StartClient();
        }
    }
}