using UnityEngine;

/// <summary>
/// Builds directed playfield polylines. Implementations write into a reused <see cref="ChannelSet"/>.
/// </summary>
public interface IChannelGenerator
{
    void Generate(in ChannelGenerationParams parameters, Rect playfield, ChannelSet destination);
}
