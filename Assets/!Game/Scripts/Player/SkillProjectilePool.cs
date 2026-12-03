using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.SceneManagement;

// Shared server-side pool for normal attacks and skills, one per scene.
// Four initial instances are shared by all players, not four per player.
public sealed class SkillProjectilePool : MonoBehaviour
{
    private const int InitialPoolSize = 4;
    private static readonly Dictionary<int, SkillProjectilePool> scenePools = new();
    private readonly Dictionary<GameObject, List<ManaProjectile>> buckets = new();
    private int sceneHandle;

    public static SkillProjectilePool GetOrCreateFor(GameObject requester)
    {
        if (requester == null) return null;
        Scene scene = requester.scene;
        // Persistent players can be in the special DDOL scene.
        // Never place scene-local projectiles in DDOL.
        if (!scene.IsValid() || !scene.isLoaded || scene.name == "DontDestroyOnLoad")
            scene = SceneManager.GetActiveScene();
        return GetOrCreate(scene);
    }

    public static SkillProjectilePool GetOrCreate(Scene scene)
    {
        NetworkManager manager = NetworkManager.Singleton;
        if (manager == null || !manager.IsServer || !manager.IsListening ||
            !scene.IsValid() || !scene.isLoaded || scene.name == "DontDestroyOnLoad")
            return null;
        if (scenePools.TryGetValue(scene.handle, out var pool) && pool != null)
            return pool;

        GameObject root = new GameObject("SkillProjectilePool");
        SceneManager.MoveGameObjectToScene(root, scene);
        pool = root.AddComponent<SkillProjectilePool>();
        pool.sceneHandle = scene.handle;
        scenePools[scene.handle] = pool;
        return pool;
    }

    public bool TryLaunch(GameObject prefab, Vector3 origin, Vector2 direction,
        float speed, int damage, bool crit, ulong clientId, DamageSourceType source)
    {
        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer ||
            !NetworkManager.Singleton.IsListening || !gameObject.scene.isLoaded || prefab == null ||
            prefab.GetComponent<NetworkObject>() == null || prefab.GetComponent<ManaProjectile>() == null)
            return false;

        if (!buckets.TryGetValue(prefab, out var bucket))
        {
            bucket = new List<ManaProjectile>(InitialPoolSize);
            buckets.Add(prefab, bucket);
            for (int i = 0; i < InitialPoolSize; i++)
            {
                ManaProjectile item = Create(prefab, origin);
                if (item != null) bucket.Add(item);
            }
        }

        ManaProjectile projectile = null;
        for (int i = bucket.Count - 1; i >= 0; i--)
        {
            ManaProjectile item = bucket[i];
            if (item == null || !item.IsSpawned)
            {
                bucket.RemoveAt(i);
                continue;
            }
            if (projectile == null && item.IsAvailableForPool) projectile = item;
        }

        // Four is the initial capacity, not a hard limit. Never overwrite a flying/impacting projectile.
        if (projectile == null)
        {
            projectile = Create(prefab, origin);
            if (projectile == null) return false;
            bucket.Add(projectile);
        }

        projectile.transform.position = origin;
        NetworkTransform networkTransform = projectile.GetComponent<NetworkTransform>();
        if (networkTransform != null)
        {
            // Prefab must use server-authoritative NetworkTransform, as the projectile is server-owned.
            networkTransform.Teleport(origin, projectile.transform.rotation, projectile.transform.localScale);
        }
        projectile.InitializeAndActivate(direction, speed, damage, crit, clientId, source);
        return true;
    }

    private ManaProjectile Create(GameObject prefab, Vector3 origin)
    {
        // Do not parent spawned NetworkObjects under the non-networked pool object.
        GameObject go = Instantiate(prefab, origin, Quaternion.identity);
        SceneManager.MoveGameObjectToScene(go, gameObject.scene);
        ManaProjectile projectile = go.GetComponent<ManaProjectile>();
        NetworkObject netObject = go.GetComponent<NetworkObject>();
        if (projectile == null || netObject == null)
        {
            Destroy(go);
            return null;
        }
        // Do not migrate scene-local projectiles when the active scene changes.
        netObject.ActiveSceneSynchronization = false;
        netObject.Spawn(true); // destroyWithScene
        // ManaProjectile.OnNetworkSpawn initializes the idle state on all peers.
        return projectile;
    }

    private void OnDestroy()
    {
        if (scenePools.TryGetValue(sceneHandle, out var pool) && pool == this)
            scenePools.Remove(sceneHandle);
        // Spawn(true) lets NGO despawn projectile objects during scene unload.
        buckets.Clear();
    }
}
