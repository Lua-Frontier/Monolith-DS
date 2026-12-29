using System.Numerics;
using Content.Client.UserInterface.Controls;
using Content.Shared.CCVar;
using Content.Shared._SCM.CCVar;
using Robust.Client.Graphics;
using Robust.Shared.Configuration;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class AdaptiveViewportIntegrationTest
{
    [Test]
    public async Task WindowFillKeepsRenderTierAndInputCentered()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var client = pair.Client;
        await client.WaitAssertion(() =>
        {
            using var shader = client.ProtoMan.Index<ShaderPrototype>("SCMSharpScale").InstanceUnique();
            shader.SetParameter("OUTPUT_SCALE", new Vector2(1.1f));
            var cfg = client.ResolveDependency<IConfigurationManager>();
            cfg.SetCVar(CCVars.ViewportStretch, true);
            cfg.SetCVar(CCVars.ViewportVerticalFit, true);
            using var main = new MainViewport();
            var viewport = main.Viewport;
            // Mirror ViewportUIController.ReloadViewport on the gameplay screen.
            viewport.HorizontalExpand = true;
            viewport.VerticalExpand = true;
            viewport.ViewportSize = new Vector2i(896, 480);
            var window = new Vector2(1852, 1056);
            main.Measure(window);
            main.Arrange(UIBox2.FromDimensions(Vector2.Zero, window));

            void Check(bool integer, bool fill, bool low, int tier, float width)
            {
                cfg.SetCVar(CCVars.ViewportScaleRender, !low);
                cfg.SetCVar(CCVars.ViewportSnapToleranceMargin, integer ? 64 : 0);
                cfg.SetCVar(SCMCVars.AdaptiveViewport, fill);
                main.UpdateCfg();
                var matrix = viewport.GetLocalToScreenMatrix();
                var buffer = (Vector2) viewport.ViewportSize * tier;
                var center = Vector2.Transform(buffer / 2, matrix);
                Assert.That(viewport.CurrentRenderScale, Is.EqualTo(tier));
                Assert.That(Vector2.Distance(center, window / 2), Is.LessThan(1f));
                Assert.That(matrix.M11 * buffer.X, Is.EqualTo(width).Within(0.01f));
            }

            Check(true, false, false, 2, 1792);
            Check(true, true, false, 2, 1971);
            Check(true, true, true, 1, 1971);
            // Legacy stretch truncates both box edges to whole pixels.
            Check(false, true, false, 3, 1970); // SCM
        });
        await pair.CleanReturnAsync();
    }
}
