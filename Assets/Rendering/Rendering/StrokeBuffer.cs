using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;

/// <summary>
/// Two <see cref="Stroke"/> buffers that alternate, so a frame writes the buffer the GPU is not still reading.
/// <see cref="Write"/> locks the next buffer for a job to fill; <see cref="EndWrite"/> publishes it for
/// <see cref="StrokeRenderer.Draw"/>.
/// </summary>
public sealed class StrokeBuffer
{
    const GraphicsBuffer.UsageFlags Usage = GraphicsBuffer.UsageFlags.LockBufferForWrite;

    GraphicsBuffer[] _buffers;
    GraphicsBuffer _locked;
    int _capacity;
    int _index;

    /// <summary>Locks <paramref name="count"/> rows of the buffer the GPU is not reading.</summary>
    public NativeArray<Stroke> Write(int count)
    {
        if (_buffers == null || count > _capacity)
            Allocate(Mathf.NextPowerOfTwo(count));

        GraphicsBuffer buffer = _buffers[_index];
        _index ^= 1;
        _locked = buffer;
        return buffer.LockBufferForWrite<Stroke>(0, count);
    }

    /// <summary>Unlocks the buffer from <see cref="Write"/> and returns it, ready to draw.</summary>
    public GraphicsBuffer EndWrite(int count)
    {
        _locked.UnlockBufferAfterWrite<Stroke>(count);
        GraphicsBuffer written = _locked;
        _locked = null;
        return written;
    }

    public void Dispose()
    {
        if (_buffers == null)
            return;

        _buffers[0].Dispose();
        _buffers[1].Dispose();
        _buffers = null;
        _locked = null;
        _capacity = 0;
        _index = 0;
    }

    void Allocate(int capacity)
    {
        Dispose();
        _capacity = capacity;
        int stride = UnsafeUtility.SizeOf<Stroke>();
        _buffers = new GraphicsBuffer[2];
        _buffers[0] = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Usage, capacity, stride);
        _buffers[1] = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Usage, capacity, stride);
    }
}
