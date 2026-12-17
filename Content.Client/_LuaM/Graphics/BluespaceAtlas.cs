/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.Utility;
using Robust.Shared.Configuration;
using Robust.Shared.Utility;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Content.Client._LuaM.Graphics;

/// <summary>
/// Packs the bluespace RSIs once at client startup. Keep metaAtlas disabled on these
/// sheets so the engine can release their original textures after the swap.
/// </summary>
internal sealed partial class BluespaceAtlas : IPostInjectInit, IDisposable
{
    private const int FrameSize = 32;
    private const int Border = 1;
    private const int Cell = FrameSize + 2 * Border;
    private const int Columns = 2048 / Cell;
    private const int Side = Columns * Cell;

    [Dependency] private IResourceCache _cache = default!;
    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private ILogManager _log = default!;

    private readonly HashSet<ResPath> _paths = new()
    {
        new("/Textures/_DV/Objects/Misc/fire_extinguisher_bluespace.rsi"),
        new("/Textures/_DV/Objects/Specific/Chemistry/beaker_bluespace.rsi"),
        new("/Textures/_DV/Objects/Specific/Hydroponics/plant_bag_holding.rsi"),
        new("/Textures/_LuaM/Objects/Misc/module.rsi"),
        new("/Textures/_LuaM/Objects/Specific/StoragePlate.rsi"),
        new("/Textures/_LuaM/Structures/Storage/closet.rsi"),
        new("/Textures/_LuaM/Structures/Storage/Crates/bscrates.rsi"),
        new("/Textures/_NF/Clothing/Back/Backpacks/holding.rsi"),
        new("/Textures/_NF/Clothing/Back/Duffels/holding.rsi"),
        new("/Textures/_NF/Clothing/Back/Messenger/holding.rsi"),
        new("/Textures/_NF/Clothing/Back/Satchels/holding.rsi"),
        new("/Textures/_NF/Objects/Misc/stock_parts.rsi"),
        new("/Textures/_NF/Objects/Specific/Chemistry/jug_bluespace.rsi"),
        new("/Textures/_NF/Objects/Specific/Chemistry/vial_bluespace.rsi"),
        new("/Textures/_NF/Objects/Specific/Engineering/construction_bag.rsi"),
        new("/Textures/_NF/Objects/Specific/Mining/ore_bag_holding.rsi"),
        new("/Textures/_NF/Objects/Tanks/bluespace_air_tank.rsi"),
        new("/Textures/_NF/Objects/Tanks/bluespace_pocket_tank.rsi"),
        new("/Textures/Objects/Specific/Chemistry/syringe.rsi"),
    };

    private readonly List<(AtlasTexture[] Frames, int[] Slots)> _frames = new();
    private Image<Rgba32>? _sheet;
    private OwnedTexture? _atlas;
    private int _count;

    public void PostInject()
    {
        if (_config.GetCVar(Robust.Shared.CVars.ResRSIAtlasSize) >= Side)
            _cache.OnRsiLoaded += Collect;
    }

    private static Vector2i Origin(int index)
        => new(index % Columns * Cell + Border, index / Columns * Cell + Border);

    private void Collect(RsiLoadedEventArgs args)
    {
        if (!_paths.Remove(args.Path) || args.Atlas is not Image<Rgba32> source)
            return;

        var rsi = args.Resource.RSI;
        if (rsi.Size != new Vector2i(FrameSize, FrameSize))
            return;

        // The source is valid only during this callback, including for compiled .rsic files.
        // Leave the transparent border around every frame untouched, even within a single RSI.
        try
        {
            _sheet ??= new Image<Rgba32>(Configuration.Default, Side, Side);
            var slots = new Dictionary<Vector2i, int>();
            foreach (var state in rsi)
            {
                var offsets = args.AtlasOffsets[state.StateId];
                for (var dir = 0; dir < offsets.Length; dir++)
                {
                    // FoldDelays repeats source coordinates when directions have different timings.
                    var indices = new int[offsets[dir].Length];
                    for (var i = 0; i < indices.Length; i++)
                    {
                        var pos = offsets[dir][i];
                        if (!slots.TryGetValue(pos, out var slot))
                        {
                            if (_count == Columns * Columns)
                            {
                                _log.GetSawmill("bluespace").Warning("Atlas full. Keeping original RSI textures.");
                                EndCollection();
                                return;
                            }

                            slot = _count++;
                            source.Blit(UIBox2i.FromDimensions(pos, rsi.Size), _sheet, Origin(slot));
                            slots.Add(pos, slot);
                        }

                        indices[i] = slot;
                    }

                    _frames.Add((state.Icons[dir], indices));
                }
            }
        }
        catch (Exception e)
        {
            EndCollection();
            _log.GetSawmill("bluespace").Warning($"Failed to pack {args.Path}. Keeping original textures. {e}");
        }
    }

    public void Upload()
    {
        try
        {
            if (_sheet == null || _count == 0)
                return;

            // Prepare every view before publishing. The RSI states, animation timing,
            // direction tables and click maps retain their original identities.
            _atlas = _clyde.LoadTextureFromImage(_sheet, "luam-bluespace");
            var views = new AtlasTexture[_count];
            var size = new Vector2i(FrameSize, FrameSize);
            for (var i = 0; i < views.Length; i++)
                views[i] = new AtlasTexture(_atlas, UIBox2.FromDimensions(Origin(i), size));

            foreach (var (frames, slots) in _frames)
            {
                for (var i = 0; i < frames.Length; i++)
                    frames[i] = views[slots[i]];
            }
        }
        catch (Exception e)
        {
            _log.GetSawmill("bluespace").Warning($"Atlas upload failed. Keeping original textures. {e}");
        }
        finally
        {
            EndCollection();
        }
    }

    private void EndCollection()
    {
        _cache.OnRsiLoaded -= Collect;
        _sheet?.Dispose();
        _sheet = null;
        _frames.Clear();
        _paths.Clear();
    }

    public void Dispose()
    {
        EndCollection();
        _atlas?.Dispose();
        _atlas = null;
    }
}
