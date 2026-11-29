// New Frontiers - This file is licensed under AGPLv3
// Copyright (c) 2024 New Frontiers Contributors
// See AGPLv3.txt for details.
using Content.Shared._NF.Shuttles.Events;
using Content.Shared.Shuttles.BUIStates;
using Content.Shared.Shuttles.Components;
using Robust.Shared.Physics.Components;
using System.Numerics;
using Content.Shared._Mono.Company;
using Robust.Client.Graphics;
using Robust.Shared.Collections;
using Robust.Shared.Prototypes;

namespace Content.Client.Shuttles.UI
{
    public partial class ShuttleNavControl // Mono
    {
        public InertiaDampeningMode DampeningMode { get; set; }

        public bool HideTarget { get; set; } = false;
        public bool HideCoords { get; set; } = false; // LuaM: removed upstream in Mono #4368, still used by map target drawing
        public Vector2? Target { get; set; } = null;
        public NetEntity? TargetEntity { get; set; } = null;

        /// <summary>
        /// Whether the shuttle is currently in FTL. This is used to disable the Park button
        /// while in FTL to prevent parking while traveling.
        /// </summary>
        public bool InFtl { get; set; }

        private void NfUpdateState(NavInterfaceState state)
        {
            if (state.MaxIffRange != null)
                MaximumIFFDistance = state.MaxIffRange.Value;
            HideCoords = state.HideCoords;
            Target = state.Target;
            TargetEntity = state.TargetEntity;
            HideTarget = state.HideTarget;

            if (!EntManager.GetCoordinates(state.Coordinates).HasValue ||
                !EntManager.TryGetComponent(EntManager.GetCoordinates(state.Coordinates).GetValueOrDefault().EntityId,out TransformComponent? transform) ||
                !EntManager.TryGetComponent(transform.GridUid, out PhysicsComponent? physicsComponent))
            {
                return;
            }

            DampeningMode = state.DampeningMode;

            // Check if the entity has an FTLComponent which indicates it's in FTL
            if (transform.GridUid != null)
            {
                InFtl = EntManager.HasComponent<FTLComponent>(transform.GridUid);
            }
            else
            {
                InFtl = false;
            }
        }

        // New Frontiers - Maximum IFF Distance - checks distance to object, draws if closer than max range
        // This code is licensed under AGPLv3. See AGPLv3.txt
        private bool NfCheckShouldDrawIffRangeCondition(bool shouldDrawIff, Vector2 distance)
        {
            if (shouldDrawIff && MaximumIFFDistance >= 0.0f)
            {
                if (distance.Length() > MaximumIFFDistance)
                {
                    shouldDrawIff = false;
                }
            }

            return shouldDrawIff;
        }

        private static void NfAddBlipToList(List<BlipData> blipDataList, bool isOutsideRadarCircle, Vector2 uiPosition, int uiXCentre, int uiYCentre, Color color)
        {
            blipDataList.Add(new BlipData
            {
                IsOutsideRadarCircle = isOutsideRadarCircle,
                UiPosition = uiPosition,
                VectorToPosition = uiPosition - new Vector2(uiXCentre, uiYCentre),
                Color = color
            });
        }

        private static void NfAddBlipToList(List<BlipData> blipDataList, bool isOutsideRadarCircle, Vector2 uiPosition, int uiXCentre, int uiYCentre, Color color, EntityUid gridUid = default)
        {
            // Check if the entity has a company component and use that color if available
            Color blipColor = color;

            if (gridUid != default &&
                IoCManager.Resolve<IEntityManager>().TryGetComponent(gridUid, out Shared._Mono.Company.CompanyComponent? companyComp) &&
                !string.IsNullOrEmpty(companyComp.CompanyName))
            {
                var prototypeManager = IoCManager.Resolve<IPrototypeManager>();
                if (prototypeManager.TryIndex<CompanyPrototype>(companyComp.CompanyName, out var prototype) && prototype != null)
                {
                    blipColor = prototype.Color;
                }
            }

            blipDataList.Add(new BlipData
            {
                IsOutsideRadarCircle = isOutsideRadarCircle,
                UiPosition = uiPosition,
                VectorToPosition = uiPosition - new Vector2(uiXCentre, uiYCentre),
                Color = blipColor
            });
        }

        /**
         * Frontier - Adds blip style triangles that are on ships or pointing towards ships on the edges of the radar.
         * Draws blips at the BlipData's uiPosition and uses VectorToPosition to rotate to point towards ships.
         */
        // LuaM-start: the same triangles without a new dictionary and four arrays per blip on every frame
        private readonly RadarPrimitiveBatch _nfBlipBatch = new(DrawPrimitiveTopology.TriangleList);

        private void NfDrawBlips(DrawingHandleBase handle, List<BlipData> blipDataList)
        {
            foreach (var blipData in blipDataList)
            {
                var p0 = new Vector2(0, 0);
                var p1 = new Vector2(RadarBlipSize, 0);
                var p2 = new Vector2(RadarBlipSize * 0.5f, RadarBlipSize);

                if (blipData.IsOutsideRadarCircle)
                {
                    // Calculate the angle of rotation
                    var angle = (float) Math.Atan2(blipData.VectorToPosition.Y, blipData.VectorToPosition.X) + -1.6f;

                    // Rotate each vertex
                    var cos = (float) Math.Cos(angle);
                    var sin = (float) Math.Sin(angle);
                    p0 = new Vector2(p0.X * cos - p0.Y * sin, p0.X * sin + p0.Y * cos);
                    p1 = new Vector2(p1.X * cos - p1.Y * sin, p1.X * sin + p1.Y * cos);
                    p2 = new Vector2(p2.X * cos - p2.Y * sin, p2.X * sin + p2.Y * cos);
                }

                var triangleCenterVector = (p0 + p1 + p2) / 3;
                var uiPosition = blipData.UiPosition * UIScale;

                var vertices = _nfBlipBatch.Get(blipData.Color);
                vertices.Add(uiPosition + (p0 - triangleCenterVector) * UIScale);
                vertices.Add(uiPosition + (p1 - triangleCenterVector) * UIScale);
                vertices.Add(uiPosition + (p2 - triangleCenterVector) * UIScale);
            }

            // One draw call for every color we have
            _nfBlipBatch.Draw(handle);
        }
        // LuaM-end
    }
}
