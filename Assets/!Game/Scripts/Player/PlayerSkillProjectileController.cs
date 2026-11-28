using Unity.Netcode;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(PlayerCore))]
[RequireComponent(typeof(NetworkObject))]
public class PlayerSkillProjectileController : NetworkBehaviour
{
    [SerializeField] private PlayerCore core;
    [Header("Aim (optional)")]
    [SerializeField] private CombatTargetSelector knightTargetSelector;
    [SerializeField] private CombatTargetSelector mageTargetSelector;
    [Header("Spawn origin (optional; defaults to Player root)")]
    [SerializeField] private Transform knightFirePoint;
    [SerializeField] private Transform mageFirePoint;

    private void Awake()
    {
        if (core == null) core = GetComponent<PlayerCore>();
    }

    public Vector2 GetAimDirection(PlayerClassType playerClass)
    {
        Vector2 fallback = Vector2.down;
        if (core != null && core.playerMovement != null)
        {
            Vector2 input = core.playerMovement.moveInput;
            Vector2 last = core.playerMovement.netLastInput.Value;
            fallback = input.sqrMagnitude > 0.0001f ? input : last;
        }
        CombatTargetSelector selector = playerClass == PlayerClassType.Knight
            ? knightTargetSelector : mageTargetSelector;
        Vector2 direction = selector != null && Camera.main != null
            ? selector.GetAimDirection(transform.position, fallback) : fallback;
        return SnapDirection(direction);
    }

    public bool CanRequest(
    SkillData skill,
    int rank,
    PlayerClassType playerClass)
    {
        return IsSpawned &&
               IsOwner &&
               core != null &&
               core.playerStats != null &&
               skill != null &&
               skill.IsProjectileSkill &&
               skill.CanBeUsedBy(playerClass) &&
               rank > 0 &&
               rank <= skill.maxRank &&
               skill.projectileConfig != null &&
               skill.projectileConfig.projectilePrefab != null &&
               skill.projectileConfig.projectilePrefab
                   .GetComponent<ManaProjectile>() != null &&
               skill.projectileConfig.projectilePrefab
                   .GetComponent<NetworkObject>() != null;
    }

    public void RequestProjectile(
    SkillData skill,
    int rank,
    PlayerClassType playerClass,
    Vector2 direction)
    {
        if (!CanRequest(skill, rank, playerClass))
            return;

        ProjectileSkillConfig config = skill.projectileConfig;

        float attack =
            config.damageScaling == ProjectileDamageScaling.Physical
                ? core.playerStats.finalPhysicalAttack
                : core.playerStats.finalMagicAttack;

        float rawDamage = Mathf.Max(
            0f,
            attack * skill.GetSkillValue(rank)
        );

        bool crit = Random.Range(0f, 100f) <
                    core.playerStats.finalCritRate;

        if (crit)
            rawDamage *= core.playerStats.finalCritDamageMultiplier;

        RequestProjectileServerRpc(
            skill.skillID,
            rank,
            playerClass,
            SnapDirection(direction),
            Mathf.Max(0, Mathf.RoundToInt(rawDamage)),
            crit
        );
    }

    [ServerRpc]
    private void RequestProjectileServerRpc(
    string skillID,
    int rank,
    PlayerClassType playerClass,
    Vector2 direction,
    int damage,
    bool crit,
    ServerRpcParams rpcParams = default)
    {
        if (core == null ||
            core.playerVitals == null ||
            core.playerVitals.netIsDead.Value ||
            rpcParams.Receive.SenderClientId != OwnerClientId ||
            string.IsNullOrEmpty(skillID))
        {
            return;
        }

        SkillData skill = SkillDictionary.Instance != null
            ? SkillDictionary.Instance.GetSkill(skillID)
            : null;

        if (skill == null ||
            !skill.IsProjectileSkill ||
            !skill.CanBeUsedBy(playerClass) ||
            rank < 1 ||
            rank > skill.maxRank)
        {
            return;
        }

        ProjectileSkillConfig config = skill.projectileConfig;

        if (config == null || config.projectilePrefab == null)
            return;

        Transform firePoint =
            playerClass == PlayerClassType.Knight
                ? knightFirePoint
                : mageFirePoint;

        Vector3 origin = firePoint != null
            ? firePoint.position
            : core.transform.position;

        direction = SnapDirection(direction);

        // Offset được quyết định bởi ProjectileSkillConfig.
        Vector2 offset = config.GetSpawnOffset(direction);

        origin += new Vector3(offset.x, offset.y, 0f);

        DamageSourceType source =
            playerClass == PlayerClassType.Knight
                ? DamageSourceType.Knight
                : DamageSourceType.Mage;

        SkillProjectilePool pool =
            SkillProjectilePool.GetOrCreate(gameObject.scene);

        if (pool == null ||
            !pool.TryLaunch(
                config.projectilePrefab,
                origin,
                direction,
                config.projectileSpeed,
                Mathf.Max(0, damage),
                crit,
                OwnerClientId,
                source))
        {
            Debug.LogWarning(
                $"[SkillProjectile] Spawn failed: {skillID}",
                this
            );
        }
    }

    private static Vector2 SnapDirection(Vector2 dir)
    {
        if (float.IsNaN(dir.x) || float.IsNaN(dir.y) || float.IsInfinity(dir.x) || float.IsInfinity(dir.y) ||
            dir.sqrMagnitude < 0.0001f) return Vector2.down;
        if (Mathf.Abs(dir.x) > Mathf.Abs(dir.y)) return dir.x >= 0f ? Vector2.right : Vector2.left;
        return dir.y >= 0f ? Vector2.up : Vector2.down;
    }
}
