using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Spell emission pattern and aim model. Count and speed are authored on the spell
/// or sub-emitter and injected through <see cref="SpellEmissionContext"/> at fire time.
/// Every concrete type needs a <see cref="SpellCastController"/> prefab.
/// </summary>
public interface ISpellEmitter
{
    List<EmitPoint> GetEmitPoints(SpellEmissionContext context);
}

/// <summary>
/// Spread emission: spawn at origin plus offset, fan by spread, optional stagger.
/// Concrete models are <see cref="DirectedSpellEmitter"/> and <see cref="PointSpellEmitter"/>.
/// </summary>
[System.Serializable]
public abstract class AttackEntityEmitter : ISpellEmitter
{
    [Tooltip("Total spread in degrees, centered on forward. 0 = all same direction, 30 = narrow cone, 360 = full circle.")]
    [Range(0f, 360f)]
    public float spreadDegrees = 0f;

    [Tooltip("Center of the spread in degrees (0 = right/X+, 90 = up/Y+). Overridden by forward vector at emit time when non-zero.")]
    [Range(-180f, 180f)]
    public float forwardDegrees = 0f;

    [Tooltip("Seconds over which to spread emissions. 0 = all at once; >0 = first at 0, last at this time, evenly spaced.")]
    [Min(0f)]
    public float emitDuration = 0f;

    [Header("Spawn position")]
    [Tooltip("Offset applied to the given origin (e.g. player position). Final spawn position = origin + offset.")]
    public RelativeToPlayerSpawnCriteria relativeToPlayerSpawnCriteria;

    /// <summary>
    /// Returns one entry per emitted entity: position, direction, and time offset.
    /// Count and speed come from <paramref name="context"/>; they are not stored on the emitter.
    /// </summary>
    public List<EmitPoint> GetEmitPoints(SpellEmissionContext context)
    {
        if (context.count <= 0)
            return new List<EmitPoint>(0);

        int count = context.count;
        var list = new List<EmitPoint>(count);

        float2 baseDir = math.lengthsq(context.forward) > 0.0001f
            ? math.normalize(context.forward)
            : DegreesToDirection(forwardDegrees);

        var directions = GetDirections(baseDir, count);
        float duration = emitDuration > 0f ? emitDuration : 0f;
        float timeStep = (count > 1 && duration > 0f) ? duration / (count - 1) : 0f;

        float2 offset = new float2(relativeToPlayerSpawnCriteria.offsetFromPlayer.x, relativeToPlayerSpawnCriteria.offsetFromPlayer.y);
        float2 spawnPosition = context.origin + offset;

        for (int i = 0; i < directions.Count; i++)
        {
            float timeOffset = (count == 1 || duration <= 0f) ? 0f : timeStep * i;
            list.Add(new EmitPoint { position = spawnPosition, direction = directions[i], timeOffset = timeOffset });
        }

        return list;
    }

    /// <summary>
    /// Returns normalized directions: count rays evenly distributed over spreadDegrees centered on forward.
    /// </summary>
    internal List<float2> GetDirections(float2 forward, int count)
    {
        var dirs = new List<float2>(count > 0 ? count : 0);
        if (count <= 0) return dirs;

        float centerDeg = math.degrees(math.atan2(forward.y, forward.x));
        float spread = math.radians(spreadDegrees);

        if (count == 1 || spread <= 0f)
        {
            dirs.Add(forward);
            return dirs;
        }

        float startRad = math.radians(centerDeg - spreadDegrees * 0.5f);
        float stepRad = spread / count;
        for (int i = 0; i < count; i++)
        {
            float rad = startRad + stepRad * i;
            dirs.Add(new float2(math.cos(rad), math.sin(rad)));
        }
        return dirs;
    }

    static float2 DegreesToDirection(float degrees)
    {
        float r = math.radians(degrees);
        return new float2(math.cos(r), math.sin(r));
    }
}

/// <summary>
/// Nearest-enemy emission: search from origin within <see cref="targetRange"/>, spawn on each chosen enemy, face that enemy.
/// Player casts use <see cref="NearestEnemySpellCastController"/> to place the search origin.
/// </summary>
[System.Serializable]
public sealed class NearestEnemyEmitter : ISpellEmitter
{
    [Tooltip("Range to search for enemy targets.")]
    [Min(0f)]
    public float targetRange = 5f;

    // Lazy-initialized: Unity's [SerializeReference] deserialization bypasses constructors
    // and field initializers, so an inline `= new List<>()` would be null at runtime.
    List<float2> _targetPositionsBuffer;
    List<float2> TargetPositionsBuffer => _targetPositionsBuffer ??= new List<float2>();

    public List<EmitPoint> GetEmitPoints(SpellEmissionContext context)
    {
        if (context.count <= 0 || context.targetProvider == null)
            return new List<EmitPoint>(0);

        var positions = TargetPositionsBuffer;
        context.targetProvider.FindNearby(
            context.origin,
            targetRange,
            context.count,
            positions,
            context.excludedTarget);

        if (positions.Count == 0)
            return new List<EmitPoint>(0);

        var list = new List<EmitPoint>(positions.Count);
        for (int i = 0; i < positions.Count; i++)
        {
            float2 toEnemy = positions[i] - context.origin;
            float2 dir = math.lengthsq(toEnemy) > 0.0001f
                ? math.normalize(toEnemy)
                : new float2(-1f, 0f);
            list.Add(new EmitPoint { position = positions[i], direction = dir, timeOffset = 0f });
        }

        return list;
    }
}

/// <summary>
/// Spell emitter whose cast controller takes an origin click, then a direction click.
/// </summary>
[System.Serializable]
public sealed class DirectedSpellEmitter : AttackEntityEmitter
{
}

/// <summary>
/// Spell emitter whose cast controller commits on a single origin click.
/// </summary>
[System.Serializable]
public sealed class PointSpellEmitter : AttackEntityEmitter
{
}

/// <summary>
/// Directed grid emission. Rows advance along cast facing; columns fill across each row.
/// Row width is <see cref="startRowWidth"/> plus <see cref="rowWidthIncrease"/> per row.
/// A zero increase is a prism; a positive increase is a cone.
/// Player casts use <see cref="GridSpellCastController"/>.
/// </summary>
[System.Serializable]
public sealed class GridSpellEmitter : ISpellEmitter
{
    const int MaxRows = 1024;

    [Tooltip("Width of one spawn cell, across cast facing.")]
    [Min(0.01f)]
    public float cellWidth = 20f;

    [Tooltip("Height of one spawn cell, along cast facing.")]
    [Min(0.01f)]
    public float cellHeight = 20f;

    [Tooltip("Valid spawn width of the first row.")]
    [Min(0f)]
    public float startRowWidth = 80f;

    [Tooltip("Width added to each subsequent row. 0 keeps a prism; positive values widen into a cone.")]
    public float rowWidthIncrease = 0f;

    [Tooltip("Seconds between row spawns. Every entity in a row shares that row's time offset.")]
    [Min(0f)]
    public float rowInterval = 0.1f;

    public List<EmitPoint> GetEmitPoints(SpellEmissionContext context)
    {
        if (context.count <= 0)
            return new List<EmitPoint>(0);

        float2 forward = math.lengthsq(context.forward) > 0.0001f
            ? math.normalize(context.forward)
            : new float2(-1f, 0f);
        float2 right = new float2(-forward.y, forward.x);

        var list = new List<EmitPoint>(context.count);
        int remaining = context.count;

        for (int row = 0; row < MaxRows && remaining > 0; row++)
        {
            int columns = ColumnsInRow(row);
            if (columns <= 0)
                continue;

            int spawnCount = math.min(columns, remaining);
            float2 rowCenter = context.origin + forward * (row * cellHeight);
            float timeOffset = row * rowInterval;
            float start = -0.5f * (spawnCount - 1) * cellWidth;

            for (int col = 0; col < spawnCount; col++)
            {
                float lateral = start + col * cellWidth;
                list.Add(new EmitPoint
                {
                    position = rowCenter + right * lateral,
                    direction = forward,
                    timeOffset = timeOffset
                });
            }

            remaining -= spawnCount;
        }

        return list;
    }

    int ColumnsInRow(int row)
    {
        float width = startRowWidth + row * rowWidthIncrease;
        if (width <= 0f || cellWidth <= 0f)
            return 0;

        return (int)math.floor(width / cellWidth);
    }
}

/// <summary>
/// One spawn slot from an emitter: position, normalized direction, and time offset (seconds from emit). Payload is built by the handler.
/// </summary>
public struct EmitPoint
{
    public float2 position;
    public float2 direction;
    /// <summary>Seconds after the cast emit time when this should spawn. 0 = same instant.</summary>
    public float timeOffset;
}
