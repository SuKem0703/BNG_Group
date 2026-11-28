using UnityEngine;

public enum ProjectileSpawnMode
{
    Default = 0,
    DirectionalOffset = 1
}

[CreateAssetMenu(
    fileName = "New Projectile Config",
    menuName = "Skill Tree/Projectile Config"
)]
public class ProjectileSkillConfig : ScriptableObject
{
    public GameObject projectilePrefab;

    public ProjectileDamageScaling damageScaling;

    [Min(0f)]
    public float projectileSpeed;

    [Header("Spawn Settings")]
    public ProjectileSpawnMode spawnMode;

    public ProjectileSpawnOffsets spawnOffsets;

    public Vector2 GetSpawnOffset(Vector2 direction)
    {
        if (spawnMode != ProjectileSpawnMode.DirectionalOffset)
            return Vector2.zero;

        return spawnOffsets.GetOffset(direction);
    }
}