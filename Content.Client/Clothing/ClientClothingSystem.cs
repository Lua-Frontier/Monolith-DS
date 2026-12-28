using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Numerics;
using Content.Client.DisplacementMap;
using Content.Client.Inventory;
using Content.Shared.Clothing;
using Content.Shared.Clothing.Components;
using Content.Shared.Clothing.EntitySystems;
using Content.Shared.DisplacementMap;
using Content.Shared.Humanoid;
using Content.Shared.Inventory;
using Content.Shared.Inventory.Events;
using Content.Shared.Item;
using Content.Shared.Tag; // SCM
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Prototypes; // SCM
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.TypeSerializers.Implementations;
using Robust.Shared.Utility;
using static Robust.Client.GameObjects.SpriteComponent;

namespace Content.Client.Clothing;

public sealed partial class ClientClothingSystem : ClothingSystem
{
    public const string Jumpsuit = "jumpsuit";
    private const string Shoes = "shoes"; // SCM
    private const string HelmetOptics = "head-optics"; // SCM
    private const string HardsuitGlow = "outerClothing-glow"; // SCM

    /// <summary>
    /// This is a shitty hotfix written by me (Paul) to save me from renaming all files.
    /// For some context, im currently refactoring inventory. Part of that is slots not being indexed by a massive enum anymore, but by strings.
    /// Problem here: Every rsi-state is using the old enum-names in their state. I already used the new inventoryslots ALOT. tldr: its this or another week of renaming files.
    /// </summary>
    private static readonly Dictionary<string, string> TemporarySlotMap = new()
    {
        {"head", "HELMET"},
        {"eyes", "EYES"},
        {"ears", "EARS"},
        {"mask", "MASK"},
        {"outerClothing", "OUTERCLOTHING"},
        {Jumpsuit, "INNERCLOTHING"},
        {"neck", "NECK"},
        // SCM-start
        {"bodycam", "NECK"},
        {"necklace", "NECK"},
        {"finger", "FINGER"},
        {"watches", "HAND"},
        {"hairpin", "HELMET"},
        {"underweart", "UNDERWEART"},
        {"underwearb", "UNDERWEARB"},
        {"socks", "SOCKS"},
        // SCM-end
        {"back", "BACKPACK"},
        {"belt", "BELT"},
        {"gloves", "HAND"},
        {Shoes, "FEET"},
        {"id", "IDCARD"},
        {"pocket1", "POCKET1"},
        {"pocket2", "POCKET2"},
        {"suitstorage", "SUITSTORAGE"},
    };

    [Dependency] private IResourceCache _cache = default!;
    [Dependency] private InventorySystem _inventorySystem = default!;
    [Dependency] private DisplacementMapSystem _displacement = default!;
    [Dependency] private SpriteSystem _sprite = default!;
    [Dependency] private TagSystem _tags = default!; // SCM

    private static readonly ProtoId<TagPrototype> HardsuitTag = "Hardsuit"; // SCM
    private static readonly ProtoId<TagPrototype> FittedBraTag = "FittedBra"; // SCM

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<ClothingComponent, GetEquipmentVisualsEvent>(OnGetVisuals);
        SubscribeLocalEvent<ClothingComponent, InventoryTemplateUpdated>(OnInventoryTemplateUpdated);

        SubscribeLocalEvent<InventoryComponent, VisualsChangedEvent>(OnVisualsChanged);
        SubscribeLocalEvent<SpriteComponent, DidUnequipEvent>(OnDidUnequip);
        SubscribeLocalEvent<InventoryComponent, AppearanceChangeEvent>(OnAppearanceUpdate);
    }

    private void OnAppearanceUpdate(EntityUid uid, InventoryComponent component, ref AppearanceChangeEvent args)
    {
        // May need to update displacement maps if the sex changed. Also required to properly set the stencil on init
        if (args.Sprite == null)
            return;

        UpdateAllSlots(uid, component);

        // No clothing equipped -> make sure the layer is hidden, though this should already be handled by on-unequip.
        if (_sprite.LayerMapTryGet((uid, args.Sprite), HumanoidVisualLayers.StencilMask, out var layer, false))
        {
            DebugTools.Assert(!args.Sprite[layer].Visible);
            _sprite.LayerSetVisible((uid, args.Sprite), layer, false);
        }
    }

    private void OnInventoryTemplateUpdated(Entity<ClothingComponent> ent, ref InventoryTemplateUpdated args)
    {
        UpdateAllSlots(ent.Owner, clothing: ent.Comp);
    }

    private void UpdateAllSlots(
        EntityUid uid,
        InventoryComponent? inventoryComponent = null,
        ClothingComponent? clothing = null)
    {
        var enumerator = _inventorySystem.GetSlotEnumerator((uid, inventoryComponent));
        while (enumerator.NextItem(out var item, out var slot))
        {
            RenderEquipment(uid, item, slot.Name, inventoryComponent, clothingComponent: clothing);
        }
    }

    // SCM-start
    // Some species share the human inventory but have their own fitted sprites.
    private string? GetVisualSpeciesId(EntityUid wearer, InventoryComponent inventory, string slot)
    {
        if (inventory.SpeciesId != null || slot is not ("balaclava" or "socks" or "gloves" or "outerClothing" or "head"))
            return inventory.SpeciesId;

        return CompOrNull<HumanoidAppearanceComponent>(wearer)?.Species.Id.ToLowerInvariant();
    }
    // SCM-end

    private void OnGetVisuals(EntityUid uid, ClothingComponent item, GetEquipmentVisualsEvent args)
    {
        if (!TryComp(args.Equipee, out InventoryComponent? inventory))
            return;

        List<PrototypeLayerData>? layers = null;
        var speciesSpecific = false; // SCM
        var speciesId = GetVisualSpeciesId(args.Equipee, inventory, args.Slot); // SCM

        // first attempt to get species specific data.
        if (speciesId != null
            && item.ClothingVisuals.TryGetValue($"{args.Slot}-{speciesId}", out var speciesLayers)
            && HasLayerStates(uid, speciesLayers)) // SCM
        {
            layers = speciesLayers;
            speciesSpecific = true; // SCM
        }

        // if that returned nothing, attempt to find generic data
        if (layers == null && !item.ClothingVisuals.TryGetValue(args.Slot, out layers))
        {
            // No generic data either. Attempt to generate defaults from the item's RSI & item-prefixes
            if (!TryGetDefaultVisuals(uid, item, args.Slot, speciesId, out layers)) // SCM
                return;
        }
        else if (!speciesSpecific && speciesId != null) // SCM
            layers = GetSpeciesStateLayers(item, layers, speciesId); // SCM

        // add each layer to the visuals
        var i = 0;
        foreach (var layer in layers)
        {
            var key = layer.MapKeys?.FirstOrDefault();
            if (key == null)
            {
                // using the $"{args.Slot}" layer key as the "bookmark" for layer ordering until layer draw depths get added
                key = $"{args.Slot}-{i}";
                i++;
            }

            item.MappedLayer = key;
            args.Layers.Add((key, layer));
        }
    }

    // SCM-start
    // -- явные clothingVisuals раньше никогда не брали состояния вида "equipped-BALACLAVA-vulpkanin", и одежду мяла карта смещения
    private List<PrototypeLayerData> GetSpeciesStateLayers(ClothingComponent clothing, List<PrototypeLayerData> layers, string speciesId)
    {
        List<PrototypeLayerData>? result = null;
        for (var i = 0; i < layers.Count; i++)
        {
            var layer = layers[i];
            var rsiPath = layer.RsiPath ?? clothing.RsiPath;
            if (layer.State == null || layer.TexturePath != null || rsiPath == null)
                continue;

            var speciesState = $"{layer.State}-{speciesId}";
            if (!_cache.GetResource<RSIResource>(SpriteSpecifierSerializer.TextureRoot / rsiPath).RSI.TryGetState(speciesState, out _))
                continue;

            result ??= new List<PrototypeLayerData>(layers);
            result[i] = new PrototypeLayerData
            {
                Shader = layer.Shader,
                RsiPath = layer.RsiPath,
                State = speciesState,
                Scale = layer.Scale,
                Rotation = layer.Rotation,
                Offset = layer.Offset,
                Visible = layer.Visible,
                Color = layer.Color,
                MapKeys = layer.MapKeys,
                RenderingStrategy = layer.RenderingStrategy,
                CopyToShaderParameters = layer.CopyToShaderParameters,
                Cycle = layer.Cycle,
                Loop = layer.Loop,
            };
        }

        return result ?? layers;
    }

    /// <summary>
    ///     Checks that every state of species specific layers exists, so a suit without that species' sprites falls back to generic ones.
    /// </summary>
    public bool HasLayerStates(EntityUid uid, List<PrototypeLayerData> layers)
    {
        if (!TryComp(uid, out SpriteComponent? sprite))
            return true;

        foreach (var layer in layers)
        {
            if (layer.State == null || layer.TexturePath != null)
                continue;

            var rsi = layer.RsiPath != null
                ? _cache.GetResource<RSIResource>(SpriteSpecifierSerializer.TextureRoot / layer.RsiPath).RSI
                : sprite.BaseRSI;

            if (rsi != null && !rsi.TryGetState(layer.State, out _))
                return false;
        }

        return true;
    }
    // SCM-end

    /// <summary>
    ///     If no explicit clothing visuals were specified, this attempts to populate with default values.
    /// </summary>
    /// <remarks>
    ///     Useful for lazily adding clothing sprites without modifying yaml. And for backwards compatibility.
    /// </remarks>
    private bool TryGetDefaultVisuals(EntityUid uid, ClothingComponent clothing, string slot, string? speciesId,
        [NotNullWhen(true)] out List<PrototypeLayerData>? layers)
    {
        layers = null;

        RSI? rsi = null;

        if (clothing.RsiPath != null)
            rsi = _cache.GetResource<RSIResource>(SpriteSpecifierSerializer.TextureRoot / clothing.RsiPath).RSI;
        else if (TryComp(uid, out SpriteComponent? sprite))
            rsi = sprite.BaseRSI;

        if (rsi == null)
            return false;

        var correctedSlot = slot;
        TemporarySlotMap.TryGetValue(correctedSlot, out correctedSlot);



        var state = $"equipped-{correctedSlot}";

        if (!string.IsNullOrEmpty(clothing.EquippedPrefix))
            state = $"{clothing.EquippedPrefix}-equipped-{correctedSlot}";

        if (clothing.EquippedState != null)
            state = $"{clothing.EquippedState}";

        // species specific
        if (speciesId != null && rsi.TryGetState($"{state}-{speciesId}", out _))
            state = $"{state}-{speciesId}";
        else if (!rsi.TryGetState(state, out _))
            return false;

        var layer = new PrototypeLayerData();
        layer.RsiPath = rsi.Path.ToString();
        layer.State = state;
        layers = new() { layer };

        // SCM-start
        if (slot == "head" && clothing.EquippedPrefix is "off" or "on" && clothing.EquippedState == null)
        {
            var optics = speciesId != null && state.EndsWith($"-{speciesId}", StringComparison.Ordinal)
                ? $"optics-HELMET-{speciesId}"
                : "optics-HELMET";
            if (rsi.TryGetState(optics, out _))
            {
                if (clothing.EquippedPrefix == "on")
                {
                    var litOptics = $"on-{optics}";
                    if (rsi.TryGetState(litOptics, out _))
                        optics = litOptics;
                }

                layers.Add(new PrototypeLayerData
                {
                    RsiPath = layer.RsiPath,
                    State = optics,
                    Shader = "unshaded",
                    MapKeys = [HelmetOptics],
                });
            }
        }
        // SCM-end

        return true;
    }

    private void OnVisualsChanged(EntityUid uid, InventoryComponent component, VisualsChangedEvent args)
    {
        var item = GetEntity(args.Item);

        if (!TryComp(item, out ClothingComponent? clothing) || clothing.InSlot == null)
            return;

        RenderEquipment(uid, item, clothing.InSlot, component, null, clothing);
    }

    private void OnDidUnequip(EntityUid uid, SpriteComponent component, DidUnequipEvent args)
    {
        if (!TryComp(uid, out InventorySlotsComponent? inventorySlots))
            return;

        if (!inventorySlots.VisualLayerKeys.TryGetValue(args.Slot, out var revealedLayers))
            return;

        // Remove old layers. We could also just set them to invisible, but as items may add arbitrary layers, this
        // may eventually bloat the player with lots of invisible layers.
        foreach (var layer in revealedLayers)
        {
            _sprite.RemoveLayer((uid, component), layer);
        }
        revealedLayers.Clear();

        // SCM-start: restore the normal boot layer when the skirt is removed.
        if (args.Slot == Jumpsuit && TryComp<ClothingComponent>(args.Equipment, out var uniform) && uniform.CoversShoes)
            RefreshShoes(uid);
        // SCM-end
    }

    public void InitClothing(EntityUid uid, InventoryComponent component)
    {
        if (!TryComp(uid, out SpriteComponent? sprite))
            return;

        var enumerator = _inventorySystem.GetSlotEnumerator((uid, component));
        while (enumerator.NextItem(out var item, out var slot))
        {
            // SCM-start
            // Initial inventory contents can arrive before GotEquippedEvent can resolve the slot.
            if (!TryComp(item, out ClothingComponent? clothing))
                continue;

            clothing.InSlot = slot.Name;
            clothing.InSlotFlag = slot.SlotFlags;
            RenderEquipment(uid, item, slot.Name, component, sprite, clothing);
            // SCM-end
        }
    }

    protected override void OnGotEquipped(EntityUid uid, ClothingComponent component, GotEquippedEvent args)
    {
        base.OnGotEquipped(uid, component, args);

        RenderEquipment(args.Equipee, uid, args.Slot, clothingComponent: component);

        // SCM-start: the wearer may already have boots on.
        if (args.Slot == Jumpsuit && component.CoversShoes)
            RefreshShoes(args.Equipee);
    }

    private void RefreshShoes(EntityUid wearer)
    {
        if (!TerminatingOrDeleted(wearer) && _inventorySystem.TryGetSlotEntity(wearer, Shoes, out var shoes))
            RenderEquipment(wearer, shoes.Value, Shoes);
    }
    // SCM-end

    private void RenderEquipment(EntityUid equipee, EntityUid equipment, string slot,
        InventoryComponent? inventory = null, SpriteComponent? sprite = null, ClothingComponent? clothingComponent = null,
        InventorySlotsComponent? inventorySlots = null)
    {
        if (!Resolve(equipee, ref inventory, ref sprite, ref inventorySlots) ||
           !Resolve(equipment, ref clothingComponent, false))
        {
            return;
        }

        if (!_inventorySystem.TryGetSlot(equipee, slot, out var slotDef, inventory))
            return;

        // Remove old layers. We could also just set them to invisible, but as items may add arbitrary layers, this
        // may eventually bloat the player with lots of invisible layers.
        if (inventorySlots.VisualLayerKeys.TryGetValue(slot, out var revealedLayers))
        {
            foreach (var key in revealedLayers)
            {
                _sprite.RemoveLayer((equipee, sprite), key);
            }
            revealedLayers.Clear();
        }
        else
        {
            revealedLayers = new();
            inventorySlots.VisualLayerKeys[slot] = revealedLayers;
        }

        var ev = new GetEquipmentVisualsEvent(equipee, slot);
        RaiseLocalEvent(equipment, ev);

        if (ev.Layers.Count == 0)
        {
            RaiseLocalEvent(equipment, new EquipmentVisualsUpdatedEvent(equipee, slot, revealedLayers), true);
            return;
        }

        // temporary, until layer draw depths get added. Basically: a layer with the key "slot" is being used as a
        // bookmark to determine where in the list of layers we should insert the clothing layers.
        bool slotLayerExists = _sprite.LayerMapTryGet((equipee, sprite), slot, out var index, false);
        if (clothingComponent.RenderLayer is { } renderLayer && _sprite.LayerMapTryGet((equipee, sprite), renderLayer, out var renderIndex, false)) // SCM
        {
            index = renderIndex; // SCM
            slotLayerExists = true; // SCM
        }

        // SCM-start: insert the entire footwear sprite between socks and the skirt.
        else if (slot == Shoes && slotLayerExists &&
            _inventorySystem.TryGetSlotEntity(equipee, Jumpsuit, out var uniform, inventory) &&
            TryComp<ClothingComponent>(uniform, out var uniformClothing) && uniformClothing.CoversShoes &&
            _sprite.LayerMapTryGet((equipee, sprite), Jumpsuit, out var hem, false))
        {
            // The insertion loop advances the index before adding each layer.
            index = hem - 1;
        }
        // SCM-end

        // SCM-start: use the same fit as the clothing covering each body part.
        var fitSlot = slot switch
        {
            "underweart" or "underwearb" => Jumpsuit,
            "socks" => Shoes,
            "necklace" or "bodycam" => "neck",
            "hairpin" when clothingComponent.EquippedState == "equipped-EARRING" => "ears",
            "hairpin" => "head",
            "finger" or "watches" => "gloves",
            _ => slot,
        };
        var sex = CompOrNull<HumanoidAppearanceComponent>(equipee)?.Sex;
        var maps = sex switch
        {
            Sex.Male when inventory.MaleDisplacements.Count > 0 => inventory.MaleDisplacements,
            Sex.Female when inventory.FemaleDisplacements.Count > 0 => inventory.FemaleDisplacements,
            _ => inventory.Displacements,
        };
        var displacementData = maps.GetValueOrDefault(slot);
        if (fitSlot != slot && displacementData == null)
        {
            displacementData = inventory.Displacements.GetValueOrDefault(slot)
                               ?? maps.GetValueOrDefault(fitSlot)
                               ?? inventory.Displacements.GetValueOrDefault(fitSlot);
        }

        // A watch worn in the gloves slot still sits on the wrist.
        if (slot == "gloves" && (clothingComponent.Slots & SlotFlags.WATCHES) != 0)
        {
            displacementData = maps.GetValueOrDefault("watches")
                               ?? inventory.Displacements.GetValueOrDefault("watches")
                               ?? displacementData;
        }

        // The narrow straps need their own fit. Other tops keep the standard underwear map.
        if (slot == "underweart" &&
            (maps.GetValueOrDefault("bra") ?? inventory.Displacements.GetValueOrDefault("bra")) is { } braMap &&
            _tags.HasTag(equipment, FittedBraTag))
        {
            displacementData = braMap;
        }
        // SCM-end

        // SCM-start: closed suits cover hands and feet that regular outerwear leaves exposed.
        if (slot == "outerClothing" &&
            inventory.Displacements.GetValueOrDefault("hardsuit") is { } hardsuitMap &&
            _tags.HasTag(equipment, HardsuitTag))
        {
            displacementData = hardsuitMap;
        }
        else if (slot == "head" &&
                 inventory.Displacements.GetValueOrDefault("hardsuitHelmet") is { } helmetMap &&
                 TryComp<AttachedClothingComponent>(equipment, out var attached) &&
                 _tags.HasTag(attached.AttachedUid, HardsuitTag))
        {
            displacementData = helmetMap;
        }
        // SCM-end

        // add the new layers
        foreach (var (key, layerData) in ev.Layers)
        {
            if (!revealedLayers.Add(key))
            {
                Log.Warning($"Duplicate key for clothing visuals: {key}. Are multiple components attempting to modify the same layer? Equipment: {ToPrettyString(equipment)}");
                continue;
            }

            if (slotLayerExists)
            {
                index++;
                // note that every insertion requires reshuffling & remapping all the existing layers.
                _sprite.AddBlankLayer((equipee, sprite), index);
                _sprite.LayerMapSet((equipee, sprite), key, index);

                if (layerData.Color != null)
                    _sprite.LayerSetColor((equipee, sprite), key, layerData.Color.Value);
                if (layerData.Scale != null)
                    _sprite.LayerSetScale((equipee, sprite), key, layerData.Scale.Value);
            }
            else
                index = _sprite.LayerMapReserve((equipee, sprite), key);

            if (sprite[index] is not Layer layer)
                continue;

            // In case no RSI is given, use the item's base RSI as a default. This cuts down on a lot of unnecessary yaml entries.
            if (layerData.RsiPath == null
                && layerData.TexturePath == null
                && layer.RSI == null
                && TryComp(equipment, out SpriteComponent? clothingSprite))
            {
                _sprite.LayerSetRsi(layer, clothingSprite.BaseRSI);
            }

            _sprite.LayerSetData((equipee, sprite), index, layerData);
            _sprite.LayerSetOffset(layer, layer.Offset + slotDef.Offset);

            if (displacementData is not null)
            {
                //Checking that the state is not tied to the current race. In this case we don't need to use the displacement maps.
                if (layerData.State is not null && GetVisualSpeciesId(equipee, inventory, slot) is { } speciesId &&
                    layerData.State.EndsWith(speciesId, StringComparison.Ordinal)) // SCM
                    continue;

                // SCM-start
                // Keep emissive layers unshaded when applying the wearer's displacement map.
                var map = key is HelmetOptics or HardsuitGlow
                    ? new DisplacementData { SizeMaps = displacementData.SizeMaps, ShaderOverride = "UnshadedDisplacement" }
                    : displacementData;
                // SCM-end
                if (_displacement.TryAddDisplacement(map, (equipee, sprite), index, key, revealedLayers))
                    index++;
            }
        }

        RaiseLocalEvent(equipment, new EquipmentVisualsUpdatedEvent(equipee, slot, revealedLayers), true);
    }
}
