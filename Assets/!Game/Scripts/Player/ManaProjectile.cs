using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Tilemaps;

[RequireComponent(typeof(Rigidbody2D), typeof(Animator), typeof(BoxCollider2D))]
public class ManaProjectile : NetworkBehaviour
{
    [Header("Settings")]
    public float lifeTime = 3f;
    public float defaultProjectileSpeed = 15f;
    public float hitAnimationDuration = 0.4f;

    [Header("Collision Settings")]
    public LayerMask targetLayer;

    [Header("Impact AOE")]
    [Tooltip("Bat: gay damage lan trong ImpactArea. Tat: chi damage trung truc tiep, van phat animation Hit. Prefab Variant co the override rieng.")]
    [SerializeField] private bool enableAOE = true;

    [Tooltip("CircleCollider2D tren child ImpactArea. Radius trong prefab la PHAN AOE CONG THEM vao ban kinh Flight BoxCollider. Khong bat buoc khi Enable AOE = false.")]
    [SerializeField] private CircleCollider2D impactArea;

    private float extraImpactRadius;

    private bool isFlightVisualActive;

    [Tooltip("Ty le damage cho ke dich khac muc tieu trung truc tiep. 0.5 = 50%.")]
    [SerializeField, Range(0f, 1f)] private float splashDamageMultiplier = 0.5f;

    private readonly List<Collider2D> impactResults = new List<Collider2D>(16);
    private readonly HashSet<Enemy> enemiesDamagedThisImpact = new HashSet<Enemy>();
    private bool hasWarnedMissingImpactArea;
    private Coroutine impactSequence;

    private int decorLayer = -1;

    private int damage;
    private bool isCritical;
    private DamageSourceType damageSource = DamageSourceType.Mage;
    private ulong ownerClientId;

    private Rigidbody2D rb;
    private Animator animator;
    private BoxCollider2D flightCollider;
    private SpriteRenderer spriteRenderer;

    private bool hasHit = false;
    private bool inUse = false;

    private const byte IdlePhase = 0;
    private const byte FlightPhase = 1;
    private const byte ImpactPhase = 2;

    // Live transitions use RPCs; these snapshots restore late-joining clients.
    private readonly NetworkVariable<byte> visualPhase = new(IdlePhase);
    private readonly NetworkVariable<Vector2> visualDirection = new(Vector2.down);
    private readonly NetworkVariable<Vector2> visualImpactOffset = new(Vector2.zero);
    private readonly NetworkVariable<float> visualImpactRadius = new(0f);

    public bool IsAvailableForPool => IsSpawned && IsServer && !inUse;

    private void Awake()
    {
        rb = GetComponent<Rigidbody2D>();
        animator = GetComponent<Animator>();
        flightCollider = GetComponent<BoxCollider2D>();
        spriteRenderer = GetComponent<SpriteRenderer>();
        decorLayer = LayerMask.NameToLayer("Decor");

        if (decorLayer < 0)
            Debug.LogWarning("[ManaProjectile] Chưa có Layer Decor. Đạn vẫn hoạt động với Enemy.", this);

        if (flightCollider != null)
            flightCollider.isTrigger = true;

        if (impactArea == null)
        {
            Transform impactChild = transform.Find("ImpactArea");
            if (impactChild != null)
                impactArea = impactChild.GetComponent<CircleCollider2D>();
        }

        if (impactArea != null)
        {
            extraImpactRadius = Mathf.Max(0f, impactArea.radius);
            impactArea.isTrigger = true;
            impactArea.enabled = false;
        }
        // Keep the root active, but hide idle projectiles before network spawn.
        SetFlightVisuals(false, Vector2.zero);
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (IsServer)
        {
            ResetLocalPoolState();
            visualPhase.Value = IdlePhase;
            return;
        }

        // NetworkVariables synchronize before the client OnNetworkSpawn.
        if (visualPhase.Value == IdlePhase)
        {
            ResetLocalPoolState();
            return;
        }

        SetFlightVisuals(true, visualDirection.Value);
        if (visualPhase.Value == ImpactPhase)
            SetHitVisuals(visualImpactOffset.Value, visualImpactRadius.Value);
    }

    public override void OnNetworkDespawn()
    {
        // Scene unload or shutdown: do not send an RPC from a despawned object.
        ResetLocalPoolState();
        base.OnNetworkDespawn();
    }

    private void ResetLocalPoolState()
    {
        inUse = false;
        hasHit = true;
        CancelInvoke(nameof(DeactivateProjectile));
        if (impactSequence != null)
        {
            StopCoroutine(impactSequence);
            impactSequence = null;
        }
        if (IsServer && rb != null)
            rb.linearVelocity = Vector2.zero;
        SetFlightVisuals(false, Vector2.zero);
        impactResults.Clear();
        enemiesDamagedThisImpact.Clear();
    }

    private void LateUpdate()
    {
        if (!isFlightVisualActive || !enableAOE)
            return;

        SyncImpactAreaFromFlight();
    }

    private void PrepareFlightAnimation(Vector2 direction)
    {
        if (animator == null)
            return;

        animator.ResetTrigger("Hit");
        animator.Rebind();
        animator.Update(0f);
        animator.SetFloat("LastInputX", direction.x);
        animator.SetFloat("LastInputY", direction.y);
        animator.Update(0f);
    }

    public void Initialize(Vector2 direction, float speed, int dmg, bool crit, ulong clientId,
        DamageSourceType source = DamageSourceType.Mage)
    {
        if (!IsServer || !IsSpawned) return;
        if (direction.sqrMagnitude < 0.0001f)
        {
            direction = Vector2.down;
        }
        else if (Mathf.Abs(direction.x) > Mathf.Abs(direction.y))
        {
            direction = direction.x >= 0f ? Vector2.right : Vector2.left;
        }
        else
        {
            direction = direction.y >= 0f ? Vector2.up : Vector2.down;
        }

        if (impactSequence != null)
        {
            StopCoroutine(impactSequence);
            impactSequence = null;
        }

        if (impactArea != null)
            impactArea.enabled = false;

        damage = Mathf.Max(0, dmg);
        isCritical = crit;
        damageSource = source;
        ownerClientId = clientId;
        hasHit = false;
        inUse = true;

        visualDirection.Value = direction;
        visualPhase.Value = FlightPhase;
        SetFlightVisuals(true, direction);
        ToggleVisualAndNetworkClientRpc(true, direction);

        float finalSpeed = speed > 0 ? speed : defaultProjectileSpeed;
        rb.linearVelocity = direction * finalSpeed;

        CancelInvoke(nameof(DeactivateProjectile));
        Invoke(nameof(DeactivateProjectile), lifeTime);
    }

    public void DeactivateForPool()
    {
        if (!IsServer || !IsSpawned) return;
        ResetLocalPoolState();
        visualPhase.Value = IdlePhase;
        ToggleVisualAndNetworkClientRpc(false, Vector2.zero);
    }

    public void InitializeAndActivate(Vector2 direction, float speed, int dmg, bool crit, ulong clientId,
        DamageSourceType source = DamageSourceType.Mage)
    {
        Initialize(direction, speed, dmg, crit, clientId, source);
    }

    private void OnTriggerEnter2D(Collider2D collision)
    {
        if (!IsServer || !inUse || hasHit || collision == null)
            return;

        if (collision.gameObject.layer == decorLayer)
        {
            if (collision.isTrigger || !IsDecorTilemapCollider(collision))
                return;

            BeginImpact(null);
            return;
        }

        if ((targetLayer.value & (1 << collision.gameObject.layer)) == 0)
            return;

        Enemy enemy = collision.GetComponentInParent<Enemy>();
        if (enemy != null && !enemy.IsDead && enemy.netHealth.Value > 0)
        {
            BeginImpact(enemy);
        }
        else
        {
            BeginImpact(null);
        }
    }

    private static bool IsDecorTilemapCollider(Collider2D collider)
    {
        return collider is TilemapCollider2D ||
               (collider is CompositeCollider2D &&
                collider.GetComponent<TilemapCollider2D>() != null);
    }

    private void BeginImpact(Enemy directTarget)
    {
        if (!IsServer || hasHit || !inUse)
            return;

        SyncImpactAreaFromFlight();
        hasHit = true;
        isFlightVisualActive = false;

        CancelInvoke(nameof(DeactivateProjectile));
        impactSequence = StartCoroutine(HandleHitSequence(directTarget));
    }

    private void SyncImpactAreaFromFlight()
    {
        if (!enableAOE || flightCollider == null || impactArea == null)
            return;

        impactArea.offset = flightCollider.offset;

        float halfWidth = Mathf.Abs(flightCollider.size.x) * 0.5f;
        float halfHeight = Mathf.Abs(flightCollider.size.y) * 0.5f;
        impactArea.radius = Mathf.Sqrt(halfWidth * halfWidth + halfHeight * halfHeight)
                          + extraImpactRadius;
    }

    private IEnumerator HandleHitSequence(Enemy directTarget)
    {
        rb.linearVelocity = Vector2.zero;
        if (flightCollider != null)
            flightCollider.enabled = false;

        ApplyImpactDamage(directTarget);

        Vector2 impactOffset = impactArea != null
            ? impactArea.offset
            : Vector2.zero;
        float impactRadius = impactArea != null
            ? impactArea.radius
            : 0f;

        visualImpactOffset.Value = impactOffset;
        visualImpactRadius.Value = impactRadius;
        visualPhase.Value = ImpactPhase;
        SetHitVisuals(impactOffset, impactRadius);
        PlayHitAnimationClientRpc(impactOffset, impactRadius);

        yield return new WaitForSeconds(hitAnimationDuration);

        impactSequence = null;
        DeactivateProjectile();
    }

    private void ApplyImpactDamage(Enemy directTarget)
    {
        if (!IsServer)
            return;

        enemiesDamagedThisImpact.Clear();
        Transform attacker = ResolveAttackerTransform();

        DamageEnemyOnce(directTarget, damage, attacker);

        if (!enableAOE)
            return;

        if (impactArea == null)
        {
            if (!hasWarnedMissingImpactArea)
            {
                hasWarnedMissingImpactArea = true;
                Debug.LogWarning(
                    "[ManaProjectile] Thieu child ImpactArea/CircleCollider2D: chi gay damage trung truc tiep, khong co AOE.",
                    this);
            }
            return;
        }

        impactArea.enabled = true;
        try
        {
            Physics2D.SyncTransforms();

            ContactFilter2D filter = new ContactFilter2D();
            filter.SetLayerMask(targetLayer);
            filter.useTriggers = true;

            impactResults.Clear();
            Physics2D.OverlapCollider(impactArea, filter, impactResults);

            float multiplier = Mathf.Clamp01(splashDamageMultiplier);
            if (multiplier <= 0f || damage <= 0)
                return;

            int splashDamage = Mathf.Max(1, Mathf.RoundToInt(damage * multiplier));

            foreach (Collider2D hitCollider in impactResults)
            {
                if (hitCollider == null)
                    continue;

                Enemy enemy = hitCollider.GetComponentInParent<Enemy>();
                DamageEnemyOnce(enemy, splashDamage, attacker);
            }
        }
        finally
        {
            impactArea.enabled = false;
            impactResults.Clear();
        }
    }

    private void DamageEnemyOnce(Enemy enemy, int amount, Transform attacker)
    {
        if (enemy == null || enemy.IsDead || enemy.netHealth.Value <= 0 || amount <= 0)
            return;

        if (!enemiesDamagedThisImpact.Add(enemy))
            return;

        enemy.TakeDamage(amount, damageSource, attacker, isCritical, false);
    }

    private Transform ResolveAttackerTransform()
    {
        if (NetworkManager.Singleton != null &&
            NetworkManager.Singleton.ConnectedClients.TryGetValue(ownerClientId, out var client) &&
            client.PlayerObject != null)
        {
            return client.PlayerObject.transform;
        }

        return null;
    }

    [ClientRpc]
    private void PlayHitAnimationClientRpc(Vector2 impactOffset, float impactRadius)
    {
        if (IsServer) return; // Already applied on server/host.
        SetHitVisuals(impactOffset, impactRadius);
    }

    private void SetHitVisuals(Vector2 impactOffset, float impactRadius)
    {
        isFlightVisualActive = false;
        if (flightCollider != null) flightCollider.enabled = false;
        if (impactArea != null)
        {
            impactArea.offset = impactOffset;
            impactArea.radius = impactRadius;
            impactArea.enabled = false;
        }
        if (animator != null) animator.SetTrigger("Hit");
    }

    private void DeactivateProjectile()
    {
        if (!IsServer || !IsSpawned || !inUse) return;
        DeactivateForPool();
    }

    [ClientRpc]
    private void ToggleVisualAndNetworkClientRpc(bool isActive, Vector2 direction)
    {
        if (IsServer) return;
        SetFlightVisuals(isActive, direction);
    }

    private void SetFlightVisuals(bool isActive, Vector2 direction)
    {
        if (isActive)
        {
            if (animator != null) animator.enabled = true;
            PrepareFlightAnimation(direction);
            isFlightVisualActive = true;
            if (flightCollider != null) flightCollider.enabled = true;
            if (impactArea != null) impactArea.enabled = false;
            if (spriteRenderer != null) spriteRenderer.enabled = true;
            SyncImpactAreaFromFlight();
        }
        else
        {
            isFlightVisualActive = false;
            if (animator != null) animator.enabled = false;
            if (spriteRenderer != null) spriteRenderer.enabled = false;
            if (flightCollider != null) flightCollider.enabled = false;
            if (impactArea != null) impactArea.enabled = false;
        }
    }
}
