using System.Numerics;
using Content.Client.DisplacementMap; // SCM
using Content.Shared.DisplacementMap; // SCM
using Content.Shared.Humanoid;
using Content.Shared.Humanoid.Markings;
using Content.Shared.Humanoid.Prototypes;
using Content.Shared.Inventory;
using Content.Shared.Preferences;
using Robust.Client.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Client.Humanoid;

public sealed partial class HumanoidAppearanceSystem : SharedHumanoidAppearanceSystem
{

    private const string AnimatedMarkingSuffix = "Animated"; // Forge-Change
    [Dependency] private IPrototypeManager _prototypeManager = default!;
    [Dependency] private MarkingManager _markingManager = default!;
    [Dependency] private DisplacementMapSystem _displacement = default!; // SCM
    [Dependency] private SpriteSystem _sprite = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<HumanoidAppearanceComponent, AfterAutoHandleStateEvent>(OnHandleState);
    }

    private void OnHandleState(EntityUid uid, HumanoidAppearanceComponent component, ref AfterAutoHandleStateEvent args)
    {
        UpdateSprite(component, (uid, Comp<SpriteComponent>(uid)));
    }

    private void UpdateSprite(HumanoidAppearanceComponent component, Entity<SpriteComponent> sprite)
    {
        UpdateLayers(component, sprite);
        ApplyMarkingSet(component, sprite);

        sprite.Comp[_sprite.LayerMapReserve(sprite.AsNullable(), HumanoidVisualLayers.Eyes)].Color = component.EyeColor;
    }

    private static bool IsHidden(HumanoidAppearanceComponent humanoid, HumanoidVisualLayers layer)
        => humanoid.HiddenLayers.ContainsKey(layer) || humanoid.PermanentlyHidden.Contains(layer);

    private void UpdateLayers(HumanoidAppearanceComponent component, Entity<SpriteComponent> sprite)
    {
        var oldLayers = new HashSet<HumanoidVisualLayers>(component.BaseLayers.Keys);
        component.BaseLayers.Clear();

        // add default species layers
        var speciesProto = _prototypeManager.Index(component.Species);
        var baseSprites = _prototypeManager.Index<HumanoidSpeciesBaseSpritesPrototype>(speciesProto.SpriteSet);
        foreach (var (key, id) in baseSprites.Sprites)
        {
            oldLayers.Remove(key);
            if (!component.CustomBaseLayers.ContainsKey(key))
                SetLayerData(component, sprite, key, id, sexMorph: true);
        }

        // add custom layers
        foreach (var (key, info) in component.CustomBaseLayers)
        {
            oldLayers.Remove(key);
            // Shitmed Change: For whatever reason these weren't actually ignoring the skin color as advertised.
            SetLayerData(component, sprite, key, info.Id, sexMorph: false, color: info.Color, overrideSkin: true);
        }

        UpdateCustomLayersDisplacement(component, sprite); // SCM

        // hide old layers
        // TODO maybe just remove them altogether?
        foreach (var key in oldLayers)
        {
            if (_sprite.LayerMapTryGet(sprite.AsNullable(), key, out var index, false))
                sprite.Comp[index].Visible = false;
        }
    }

    // SCM start
    private void UpdateCustomLayersDisplacement(HumanoidAppearanceComponent component, Entity<SpriteComponent> sprite)
    {
        foreach (var (key, displacement) in component.CustomLayersDisplacement)
        {
            var layerKey = $"enum.{nameof(HumanoidVisualLayers)}.{key}";
            var displacementKey = $"{layerKey}-displacement";
            var hadDisplacement = false;
            if (_sprite.LayerMapTryGet(sprite.AsNullable(), displacementKey, out var displacementIndex, false))
            {
                _sprite.LayerMapRemove(sprite.AsNullable(), displacementKey);
                _sprite.RemoveLayer(sprite.AsNullable(), displacementIndex);
                hadDisplacement = true;
            }

            if (!_sprite.LayerMapTryGet(sprite.AsNullable(), key, out var index, false))
                continue;

            if (!component.CustomBaseLayers.ContainsKey(key))
            {
                if (hadDisplacement)
                    sprite.Comp.LayerSetShader(index, null, null);
                continue;
            }

            _displacement.TryAddDisplacement(displacement, sprite, index, layerKey, new HashSet<string>());
        }
    }
    // SCM end

    private void SetLayerData(
        HumanoidAppearanceComponent component,
        Entity<SpriteComponent> sprite,
        HumanoidVisualLayers key,
        string? protoId,
        bool sexMorph = false,
        Color? color = null,
        bool overrideSkin = false) // Shitmed Change
    {
        var layerIndex = _sprite.LayerMapReserve(sprite.AsNullable(), key);
        var layer = sprite.Comp[layerIndex];
        layer.Visible = !IsHidden(component, key);

        if (color != null)
            layer.Color = color.Value;

        if (protoId == null)
            return;

        if (sexMorph)
            protoId = HumanoidVisualLayersExtension.GetSexMorph(key, component.Sex, protoId);

        var proto = _prototypeManager.Index<HumanoidSpeciesSpriteLayer>(protoId);
        component.BaseLayers[key] = proto;

        if (proto.MatchSkin && !overrideSkin) // Shitmed Change
            layer.Color = component.SkinColor.WithAlpha(proto.LayerAlpha);

        if (proto.BaseSprite != null)
            _sprite.LayerSetSprite(sprite.AsNullable(), layerIndex, proto.BaseSprite);
    }

    /// <summary>
    ///     Loads a profile directly into a humanoid.
    /// </summary>
    /// <param name="uid">The humanoid entity's UID</param>
    /// <param name="profile">The profile to load.</param>
    /// <param name="humanoid">The humanoid entity's humanoid component.</param>
    /// <remarks>
    ///     This should not be used if the entity is owned by the server. The server will otherwise
    ///     override this with the appearance data it sends over.
    /// </remarks>
    public override void LoadProfile(EntityUid uid, HumanoidCharacterProfile? profile, HumanoidAppearanceComponent? humanoid = null)
    {
        if (profile == null)
            return;

        if (!Resolve(uid, ref humanoid))
        {
            return;
        }

        var customBaseLayers = new Dictionary<HumanoidVisualLayers, CustomBaseLayerInfo>();

        var speciesPrototype = _prototypeManager.Index<SpeciesPrototype>(profile.Species);
        var markings = new MarkingSet(speciesPrototype.MarkingPoints, _markingManager, _prototypeManager);

        // Add markings that doesn't need coloring. We store them until we add all other markings that doesn't need it.
        var markingFColored = new Dictionary<Marking, MarkingPrototype>();
        foreach (var marking in profile.Appearance.Markings)
        {
            if (_markingManager.TryGetMarking(marking, out var prototype))
            {
                if (!prototype.ForcedColoring)
                {
                    markings.AddBack(prototype.MarkingCategory, marking);
                }
                else
                {
                    markingFColored.Add(marking, prototype);
                }
            }
        }

        // legacy: remove in the future?
        //markings.RemoveCategory(MarkingCategories.Hair);
        //markings.RemoveCategory(MarkingCategories.FacialHair);

        // We need to ensure hair before applying it or coloring can try depend on markings that can be invalid
        var hairColor = _markingManager.MustMatchSkin(profile.Species, HumanoidVisualLayers.Hair, out var hairAlpha, _prototypeManager)
            ? profile.Appearance.SkinColor.WithAlpha(hairAlpha)
            : profile.Appearance.HairColor;
        var hair = new Marking(profile.Appearance.HairStyleId,
            new[] { hairColor });

        var facialHairColor = _markingManager.MustMatchSkin(profile.Species, HumanoidVisualLayers.FacialHair, out var facialHairAlpha, _prototypeManager)
            ? profile.Appearance.SkinColor.WithAlpha(facialHairAlpha)
            : profile.Appearance.FacialHairColor;
        var facialHair = new Marking(profile.Appearance.FacialHairStyleId,
            new[] { facialHairColor });

        if (_markingManager.CanBeApplied(profile.Species, profile.Sex, hair, _prototypeManager))
        {
            markings.AddBack(MarkingCategories.Hair, hair);
        }
        if (_markingManager.CanBeApplied(profile.Species, profile.Sex, facialHair, _prototypeManager))
        {
            markings.AddBack(MarkingCategories.FacialHair, facialHair);
        }

        // Finally adding marking with forced colors
        foreach (var (marking, prototype) in markingFColored)
        {
            var markingColors = MarkingColoring.GetMarkingLayerColors(
                prototype,
                profile.Appearance.SkinColor,
                profile.Appearance.EyeColor,
                markings
            );
            markings.AddBack(prototype.MarkingCategory, new Marking(marking.MarkingId, markingColors));
        }

        markings.EnsureSpecies(profile.Species, profile.Appearance.SkinColor, _markingManager, _prototypeManager);
        markings.EnsureSexes(profile.Sex, _markingManager);
        markings.EnsureDefault(
            profile.Appearance.SkinColor,
            profile.Appearance.EyeColor,
            _markingManager);

        DebugTools.Assert(IsClientSide(uid));

        humanoid.MarkingSet = markings;
        humanoid.PermanentlyHidden = new HashSet<HumanoidVisualLayers>();
        humanoid.HiddenLayers = new Dictionary<HumanoidVisualLayers, SlotFlags>();
        humanoid.CustomBaseLayers = customBaseLayers;
        humanoid.Sex = profile.Sex;
        humanoid.Gender = profile.Gender;
        humanoid.Age = profile.Age;
        humanoid.Species = profile.Species;
        humanoid.SkinColor = profile.Appearance.SkinColor;
        humanoid.EyeColor = profile.Appearance.EyeColor;
        humanoid.Height = profile.Appearance.Height;
        humanoid.Width = profile.Appearance.Width;

        // Apply scaling for client-side preview (width, height)
        var sprite = Comp<SpriteComponent>(uid);
        // Check to prevent sprite scale errors for old profiles
        var width = profile.Appearance.Width <= 0.005f ? 1.0f : profile.Appearance.Width;
        var height = profile.Appearance.Height <= 0.005f ? 1.0f : profile.Appearance.Height;
        _sprite.SetScale((uid, sprite), new Vector2(width, height) * GetBaseScale(uid)); // SCM

        UpdateSprite(humanoid, (uid, sprite));
    }

    // SCM: sprite scale from the entity prototype, e.g. dwarfs are 1 x 0.8
    public Vector2 GetBaseScale(EntityUid uid)
    {
        if (!TryComp<HumanoidAppearanceComponent>(uid, out var humanoid) ||
            !_prototypeManager.TryIndex(humanoid.Species, out var species) ||
            !species.SizeFromSpriteScale)
            return Vector2.One;

        if (MetaData(uid).EntityPrototype is { } proto &&
            proto.TryComp<SpriteComponent>(out var protoSprite, EntityManager.ComponentFactory))
            return protoSprite.Scale;

        return Vector2.One;
    }

    private void ApplyMarkingSet(HumanoidAppearanceComponent humanoid, Entity<SpriteComponent> sprite)
    {
        // SCM-start
        /* SCM - Tail animation - Keep unchanged tail layers across equipment updates.
        This code is licensed under AGPLv3. See AGPLv3.txt */
        var keepTail = humanoid.ClientOldMarkings.CategoryEquals(MarkingCategories.Tail, humanoid.MarkingSet);
        ClearMarkings(humanoid.ClientOldMarkings, sprite, keepTail);
        ClearMarkings(humanoid.MarkingSet, sprite, keepTail);
        // SCM-end

        foreach (var markingList in humanoid.MarkingSet.Markings.Values)
        {
            foreach (var marking in markingList)
            {
                if (_markingManager.TryGetMarking(marking, out var markingPrototype))
                    ApplyMarking(markingPrototype, marking.MarkingColors, marking.Visible, humanoid, sprite);
            }
        }

        humanoid.ClientOldMarkings = new MarkingSet(humanoid.MarkingSet);
    }

    // SCM-start
    private void ClearMarkings(MarkingSet markings, Entity<SpriteComponent> sprite, bool keepTail)
    {
        foreach (var (category, markingList) in markings.Markings)
        {
            foreach (var marking in markingList)
            {
                if (!keepTail || category != MarkingCategories.Tail)
                    RemoveMarking(marking, sprite);

                RemoveAnimatedCounterpart(marking, sprite);
            }
        }
    }
    // SCM-end

    // Forge-Change-start: remove stale static/animated counterpart layers when refreshing markings.
    private void RemoveAnimatedCounterpart(Marking marking, Entity<SpriteComponent> spriteComp)
    {
        var markingId = marking.MarkingId;
        var counterpartId = markingId.EndsWith(AnimatedMarkingSuffix, StringComparison.Ordinal)
            ? markingId[..^AnimatedMarkingSuffix.Length]
            : $"{markingId}{AnimatedMarkingSuffix}";

        if (!_prototypeManager.TryIndex<MarkingPrototype>(counterpartId, out var counterpart))
            return;

        RemoveMarking(counterpart, spriteComp);
    }
    // Forge-Change-end

    private void RemoveMarking(Marking marking, Entity<SpriteComponent> spriteComp)
    {
        if (!_markingManager.TryGetMarking(marking, out var prototype))
        {
            return;
        }

        RemoveMarking(prototype, spriteComp);
    }
    private void RemoveMarking(MarkingPrototype prototype, Entity<SpriteComponent> spriteComp)
    { // Forge-Change
        foreach (var sprite in prototype.Sprites)
        {
            if (sprite is not SpriteSpecifier.Rsi rsi)
            {
                continue;
            }

            var layerId = $"{prototype.ID}-{rsi.RsiState}"; // Forge-Change: marking.MarkingId > prototype.ID
            // SCM-start
            RemoveMarkingLayer(spriteComp, layerId);
            if (prototype.BodyPart == HumanoidVisualLayers.Tail)
                RemoveMarkingLayer(spriteComp, $"{layerId}-underlay");
            // SCM-end
        }
    }

    // SCM-start
    private void RemoveMarkingLayer(Entity<SpriteComponent> sprite, string layerId)
    {
        if (!_sprite.LayerMapTryGet(sprite.AsNullable(), layerId, out var index, false))
            return;

        _sprite.LayerMapRemove(sprite.AsNullable(), layerId);
        _sprite.RemoveLayer(sprite.AsNullable(), index);

        var displacementKey = $"{layerId}-displacement";
        if (_sprite.LayerMapTryGet(sprite.AsNullable(), displacementKey, out var displacementIndex, false))
        {
            _sprite.LayerMapRemove(sprite.AsNullable(), displacementKey);
            _sprite.RemoveLayer(sprite.AsNullable(), displacementIndex);
        }
    }
    // SCM-end

    private void ApplyMarking(MarkingPrototype markingPrototype,
        IReadOnlyList<Color>? colors,
        bool visible,
        HumanoidAppearanceComponent humanoid,
        Entity<SpriteComponent> sprite)
    {
        if (!_sprite.LayerMapTryGet(sprite.AsNullable(), markingPrototype.BodyPart, out int targetLayer, false))
        {
            return;
        }

        visible &= !IsHidden(humanoid, markingPrototype.BodyPart);
        visible &= humanoid.BaseLayers.TryGetValue(markingPrototype.BodyPart, out var setting)
           && setting.AllowsMarkings;

        // SCM-start
        humanoid.MarkingsDisplacement.TryGetValue(markingPrototype.BodyPart, out var displacement);
        if (humanoid.Sex == Sex.Female &&
            humanoid.FemaleMarkingsDisplacement is { } femaleMaps &&
            femaleMaps.TryGetValue(markingPrototype.BodyPart, out var femaleMap))
        {
            displacement = femaleMap;
        }

        DisplacementData? underlay = null;
        if (markingPrototype.BodyPart == HumanoidVisualLayers.Tail)
        {
            var species = _prototypeManager.Index(humanoid.Species);
            var sprites = _prototypeManager.Index<HumanoidSpeciesBaseSpritesPrototype>(species.SpriteSet);
            if (sprites.TailUnderlay != null && sprites.TailOverlay != null &&
                _sprite.LayerMapTryGet(sprite.AsNullable(), HumanoidVisualLayers.Chest, out _, false))
            {
                underlay = sprites.TailUnderlay;
                displacement = sprites.TailOverlay;
            }

            // A profile can keep the same tail while changing species.
            if (markingPrototype.Sprites.Count > 0 && markingPrototype.Sprites[0] is SpriteSpecifier.Rsi first)
            {
                var key = $"{markingPrototype.ID}-{first.RsiState}";
                if (_sprite.LayerMapTryGet(sprite.AsNullable(), key, out _, false) &&
                    _sprite.LayerMapTryGet(sprite.AsNullable(), $"{key}-underlay", out _, false) != (underlay != null))
                {
                    RemoveMarking(markingPrototype, sprite);
                    if (!_sprite.LayerMapTryGet(sprite.AsNullable(), markingPrototype.BodyPart, out targetLayer, false))
                        return;
                }
            }
        }

        ApplyMarkingLayers(markingPrototype, colors, visible, humanoid, sprite, targetLayer + 1, displacement);

        // Add both passes in the same tick. The masks select the pass for the displayed direction.
        if (underlay != null &&
            _sprite.LayerMapTryGet(sprite.AsNullable(), HumanoidVisualLayers.Chest, out var chest, false))
        {
            ApplyMarkingLayers(markingPrototype, colors, visible, humanoid, sprite, chest, underlay, "-underlay");
        }
    }

    private void ApplyMarkingLayers(MarkingPrototype markingPrototype,
        IReadOnlyList<Color>? colors,
        bool visible,
        HumanoidAppearanceComponent humanoid,
        Entity<SpriteComponent> sprite,
        int firstLayer,
        DisplacementData? displacement,
        string suffix = "")
    {
        var displacementLayers = 0;
        // SCM-end

        for (var j = 0; j < markingPrototype.Sprites.Count; j++)
        {
            var markingSprite = markingPrototype.Sprites[j];

            if (markingSprite is not SpriteSpecifier.Rsi rsi)
            {
                continue;
            }

            var layerId = $"{markingPrototype.ID}-{rsi.RsiState}{suffix}"; // SCM

            if (!_sprite.LayerMapTryGet(sprite.AsNullable(), layerId, out _, false))
            {
                var layer = _sprite.AddLayer(sprite.AsNullable(), markingSprite, firstLayer + j + displacementLayers); // SCM
                _sprite.LayerMapSet(sprite.AsNullable(), layerId, layer);
                _sprite.LayerSetSprite(sprite.AsNullable(), layerId, rsi);

                // SCM-start
                // Some feline tails share their animated RSI with humans. Rest on frame zero only for these species.
                if (markingPrototype.MarkingCategory == MarkingCategories.Tail &&
                    humanoid.Species.Id is "Felinid" or "Tajaran" &&
                    !markingPrototype.ID.EndsWith(AnimatedMarkingSuffix, StringComparison.Ordinal))
                {
                    _sprite.LayerSetAutoAnimated(sprite.AsNullable(), layer, false);
                }
                // SCM-end

                // SCM start
                if (displacement != null
                    && _displacement.TryAddDisplacement(displacement, sprite, layer, layerId, new HashSet<string>()))
                {
                    displacementLayers++;
                }
                // SCM end
            }
		    // impstation edit begin - check if there's a shader defined in the markingPrototype's shader datafield, and if there is...
			if (markingPrototype.Shader != null)
			{
			// use spriteComponent's layersetshader function to set the layer's shader to that which is specified.
				sprite.Comp.LayerSetShader(layerId, markingPrototype.Shader);
			}
			// impstation edit end
            _sprite.LayerSetVisible(sprite.AsNullable(), layerId, visible);

            if (!visible) // SCM
            {
                continue;
            }

            // Okay so if the marking prototype is modified but we load old marking data this may no longer be valid
            // and we need to check the index is correct.
            // So if that happens just default to white?
            if (colors != null && j < colors.Count)
            {
                _sprite.LayerSetColor(sprite.AsNullable(), layerId, colors[j]);
            }
            else
            {
                _sprite.LayerSetColor(sprite.AsNullable(), layerId, Color.White);
            }
        }
    }

    public override void SetSkinColor(EntityUid uid, Color skinColor, bool sync = true, bool verify = true, HumanoidAppearanceComponent? humanoid = null)
    {
        if (!Resolve(uid, ref humanoid) || humanoid.SkinColor == skinColor)
            return;

        base.SetSkinColor(uid, skinColor, false, verify, humanoid);

        if (!TryComp(uid, out SpriteComponent? sprite))
            return;

        foreach (var (layer, spriteInfo) in humanoid.BaseLayers)
        {
            if (!spriteInfo.MatchSkin)
                continue;

            var index = _sprite.LayerMapReserve((uid, sprite), layer);
            sprite[index].Color = skinColor.WithAlpha(spriteInfo.LayerAlpha);
        }
    }

    public override void SetLayerVisibility(
        Entity<HumanoidAppearanceComponent> ent,
        HumanoidVisualLayers layer,
        bool visible,
        SlotFlags? slot,
        ref bool dirty)
    {
        base.SetLayerVisibility(ent, layer, visible, slot, ref dirty);

        var sprite = Comp<SpriteComponent>(ent);
        if (!_sprite.LayerMapTryGet((ent, sprite), layer, out var index, false))
        {
            if (!visible)
                return;
            index = _sprite.LayerMapReserve((ent, sprite), layer);
        }

        var spriteLayer = sprite[index];
        if (spriteLayer.Visible == visible)
            return;

        spriteLayer.Visible = visible;

        // I fucking hate this. I'll get around to refactoring sprite layers eventually I swear
        // Just a week away...

        foreach (var markingList in ent.Comp.MarkingSet.Markings.Values)
        {
            foreach (var marking in markingList)
            {
                if (_markingManager.TryGetMarking(marking, out var markingPrototype) && markingPrototype.BodyPart == layer)
                    ApplyMarking(markingPrototype, marking.MarkingColors, marking.Visible, ent, (ent.Owner, sprite));
            }
        }
    }
}
