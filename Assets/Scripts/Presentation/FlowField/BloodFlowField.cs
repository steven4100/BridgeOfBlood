using System;
using UnityEngine;

/// <summary>
/// Host for channel generation plus flow-field evaluation. Call <see cref="Rebuild"/> when inputs change.
/// </summary>
public sealed class BloodFlowField : IDisposable
{
    readonly IChannelGenerator _generator;
    readonly ChannelSet _channels;
    readonly FlowFieldEvaluator _evaluator;

    public BloodFlowField(IChannelGenerator generator)
    {
        _generator = generator;
        _channels = new ChannelSet(Unity.Collections.Allocator.Persistent);
        _evaluator = new FlowFieldEvaluator();
    }

    public ChannelSet Channels => _channels;
    public FlowFieldEvaluator Evaluator => _evaluator;
    public Texture2D Texture => _evaluator.Texture;

    public void Rebuild(
        Rect playfield,
        in ChannelGenerationParams generation,
        in FlowFieldParams field,
        AnimationCurve attractionFalloff,
        AnimationCurve longitudinalFalloff)
    {
        _generator.Generate(generation, playfield, _channels);
        _evaluator.Evaluate(_channels, field, playfield, attractionFalloff, longitudinalFalloff);
    }

    public void Dispose()
    {
        _channels.Dispose();
        _evaluator.Dispose();
    }
}
