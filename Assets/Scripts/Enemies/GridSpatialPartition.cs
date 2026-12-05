using BridgeOfBlood.Data.Enemies;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

/// <summary>
/// Uniform grid spatial partition. Build() buckets enemy indices by cell (enemy storage order unchanged).
/// </summary>
public class GridSpatialPartition : IDebugDrawable
{
    private readonly float2 _boundsMin;
    private readonly float2 _boundsMax;
    private readonly float _cellSize;
    private readonly int _gridWidth;
    private readonly int _gridHeight;
    private readonly int _totalCells;
    private int _maxEnemyCount;

    private NativeArray<int> _cellCounts;
    private NativeArray<int> _cellStarts;
    private NativeArray<int> _writeOffsets;
    private NativeArray<int> _sortedEnemyIndices;
    private NativeArray<int> _cellIndexByEnemy;
    private readonly float _boundsMaxX;
    private readonly float _boundsMaxY;
    private int _lastBuildEnemyCount;

    public int GridWidth => _gridWidth;
    public int GridHeight => _gridHeight;
    public int TotalCells => _totalCells;
    public int LastBuildEnemyCount => _lastBuildEnemyCount;

    public GridSpatialPartition(float2 boundsMin, float2 boundsMax, float cellSize, int maxEnemyCount)
    {
        _boundsMin = boundsMin;
        _boundsMax = boundsMax;
        _cellSize = math.max(0.001f, cellSize);
        _maxEnemyCount = math.max(1, maxEnemyCount);

        float spanX = boundsMax.x - boundsMin.x;
        float spanY = boundsMax.y - boundsMin.y;
        _gridWidth = math.max(1, (int)math.ceil(spanX / _cellSize));
        _gridHeight = math.max(1, (int)math.ceil(spanY / _cellSize));
        _totalCells = _gridWidth * _gridHeight;

        _boundsMaxX = boundsMax.x;
        _boundsMaxY = boundsMax.y;

        _cellCounts = new NativeArray<int>(_totalCells, Allocator.Persistent);
        _cellStarts = new NativeArray<int>(_totalCells + 1, Allocator.Persistent);
        _writeOffsets = new NativeArray<int>(_totalCells + 1, Allocator.Persistent);
        _sortedEnemyIndices = new NativeArray<int>(_maxEnemyCount, Allocator.Persistent);
        _cellIndexByEnemy = new NativeArray<int>(_maxEnemyCount, Allocator.Persistent);
    }

    public int GetCellIndex(float2 position)
    {
        if (position.x < _boundsMin.x || position.x >= _boundsMax.x ||
            position.y < _boundsMin.y || position.y >= _boundsMax.y)
            return -1;

        int cx = (int)((position.x - _boundsMin.x) / _cellSize);
        int cy = (int)((position.y - _boundsMin.y) / _cellSize);
        cx = math.clamp(cx, 0, _gridWidth - 1);
        cy = math.clamp(cy, 0, _gridHeight - 1);
        return cy * _gridWidth + cx;
    }

    /// <summary>
    /// Rebuilds cell buckets from motion positions. Does not reorder enemy column storage.
    /// Grows the per-slot arrays when the slot count passes capacity, since slots are not recycled within a round.
    /// </summary>
    public void BuildFromPositions(NativeArray<EnemyMotion> motion, NativeArray<EnemyId> ids, int aliveCount)
    {
        EnsureSlotCapacity(motion.Length);
        int slotCount = motion.Length;
        _lastBuildEnemyCount = aliveCount;

        new GridSpatialPartitionSerialBuildJob
        {
            Motion = motion,
            Ids = ids,
            SlotCount = slotCount,
            BoundsMin = _boundsMin,
            BoundsMaxX = _boundsMaxX,
            BoundsMaxY = _boundsMaxY,
            CellSize = _cellSize,
            GridWidth = _gridWidth,
            GridHeight = _gridHeight,
            TotalCells = _totalCells,
            CellCounts = _cellCounts,
            CellStarts = _cellStarts,
            WriteOffsets = _writeOffsets,
            SortedEnemyIndices = _sortedEnemyIndices,
            CellIndexByEnemy = _cellIndexByEnemy
        }.Schedule().Complete();
    }

    void EnsureSlotCapacity(int slotCount)
    {
        if (slotCount <= _maxEnemyCount)
            return;

        _maxEnemyCount = math.ceilpow2(slotCount);
        _sortedEnemyIndices.Dispose();
        _cellIndexByEnemy.Dispose();
        _sortedEnemyIndices = new NativeArray<int>(_maxEnemyCount, Allocator.Persistent);
        _cellIndexByEnemy = new NativeArray<int>(_maxEnemyCount, Allocator.Persistent);
    }

    /// <summary>
    /// Appends enemy indices in cells overlapping the radius. Indices index into enemy column arrays.
    /// </summary>
    public void QueryNeighbors(float2 position, float radius, NativeList<int> results)
    {
        float xMin = position.x - radius;
        float xMax = position.x + radius;
        float yMin = position.y - radius;
        float yMax = position.y + radius;

        int cellMinX = (int)((xMin - _boundsMin.x) / _cellSize);
        int cellMaxX = (int)((xMax - _boundsMin.x) / _cellSize);
        int cellMinY = (int)((yMin - _boundsMin.y) / _cellSize);
        int cellMaxY = (int)((yMax - _boundsMin.y) / _cellSize);

        cellMinX = math.clamp(cellMinX, 0, _gridWidth - 1);
        cellMaxX = math.clamp(cellMaxX, 0, _gridWidth - 1);
        cellMinY = math.clamp(cellMinY, 0, _gridHeight - 1);
        cellMaxY = math.clamp(cellMaxY, 0, _gridHeight - 1);

        for (int cy = cellMinY; cy <= cellMaxY; cy++)
        {
            for (int cx = cellMinX; cx <= cellMaxX; cx++)
            {
                int cellIndex = cy * _gridWidth + cx;
                int start = _cellStarts[cellIndex];
                int end = _cellStarts[cellIndex + 1];
                for (int j = start; j < end; j++)
                    results.Add(_sortedEnemyIndices[j]);
            }
        }
    }

    public void Dispose()
    {
        if (_cellCounts.IsCreated) _cellCounts.Dispose();
        if (_cellStarts.IsCreated) _cellStarts.Dispose();
        if (_writeOffsets.IsCreated) _writeOffsets.Dispose();
        if (_sortedEnemyIndices.IsCreated) _sortedEnemyIndices.Dispose();
        if (_cellIndexByEnemy.IsCreated) _cellIndexByEnemy.Dispose();
    }

    public void DrawGizmos(Transform transform)
    {
        if (transform == null) return;
        Gizmos.color = new Color(0f, 1f, 0f, 0.4f);
        for (int cy = 0; cy <= _gridHeight; cy++)
        {
            float y = _boundsMin.y + cy * _cellSize;
            Vector3 a = transform.TransformPoint(new Vector3(_boundsMin.x, y, 0f));
            Vector3 b = transform.TransformPoint(new Vector3(_boundsMax.x, y, 0f));
            Gizmos.DrawLine(a, b);
        }
        for (int cx = 0; cx <= _gridWidth; cx++)
        {
            float x = _boundsMin.x + cx * _cellSize;
            Vector3 a = transform.TransformPoint(new Vector3(x, _boundsMin.y, 0f));
            Vector3 b = transform.TransformPoint(new Vector3(x, _boundsMax.y, 0f));
            Gizmos.DrawLine(a, b);
        }

#if UNITY_EDITOR
        if (!_cellCounts.IsCreated) return;
        for (int cy = 0; cy < _gridHeight; cy++)
        {
            for (int cx = 0; cx < _gridWidth; cx++)
            {
                int cellIndex = cy * _gridWidth + cx;
                int count = _cellCounts[cellIndex];
                float centerX = _boundsMin.x + (cx + 0.5f) * _cellSize;
                float centerY = _boundsMin.y + (cy + 0.5f) * _cellSize;
                Vector3 worldCenter = transform.TransformPoint(new Vector3(centerX, centerY, 0f));
                Handles.Label(worldCenter, count.ToString());
            }
        }
#endif
    }
}
