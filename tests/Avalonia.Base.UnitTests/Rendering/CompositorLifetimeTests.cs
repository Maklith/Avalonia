using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Controls.Embedding;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Surfaces;
using Avalonia.Rendering.Composition;
using Avalonia.UnitTests;
using Avalonia.VisualTree;
using Moq;
using Xunit;

namespace Avalonia.Base.UnitTests.Rendering;

public class CompositorLifetimeTests : CompositorTestsBase
{
    [Fact]
    public void InvalidateVisual_Does_Not_Update_RenderingTarget_When_Rendering_Stopped()
    {
        using var services = new CompositorTestServices(new Size(200, 200));

        var presentationSource = services.TopLevel.GetPresentationSource();
        Assert.NotNull(presentationSource);

        var compositionTarget = ((CompositingRenderer)presentationSource.Renderer).CompositionTarget;
        Assert.True(compositionTarget.IsEnabled);
        Assert.Equal(new Size(200, 200), compositionTarget.Size);

        // Stop rendering and invalidate a visual: this should not result in an update
        services.TopLevel.StopRendering();
        ((CompositorTestServices.TopLevelImpl)services.TopLevel.PlatformImpl!).ClientSize = new Size(300, 300);
        services.TopLevel.InvalidateVisual();
        services.RunJobs();

        Assert.Equal(new Size(200, 200), compositionTarget.Size);

        // Check that restarting rendering re-queues the pending invalidation
        services.TopLevel.StartRendering();
        services.RunJobs();

        Assert.Equal(new Size(300, 300), compositionTarget.Size);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Hidden_Gpu_Target_Is_Released_Only_After_Another_Frame_Unless_Cancelled(bool cancel)
    {
        var graphics = new Mock<IPlatformGraphics>();
        graphics.Setup(x => x.CreateContext()).Returns(Mock.Of<IPlatformGraphicsContext>());
        var backend = new Mock<IPlatformRenderInterfaceContext>();
        var inner = TestServices.MockPlatformRenderInterface.RenderInterface!.CreateBackendContext(null);
        backend.SetupGet(x => x.PublicFeatures).Returns(inner.PublicFeatures);
        backend.Setup(x => x.IsReadyToCreateRenderTarget(It.IsAny<IEnumerable<IPlatformRenderSurface>>())).Returns(true);
        backend.Setup(x => x.CreateRenderTarget(It.IsAny<IEnumerable<IPlatformRenderSurface>>()))
            .Returns<IEnumerable<IPlatformRenderSurface>>(inner.CreateRenderTarget);
        var platform = new Mock<IPlatformRenderInterface>();
        platform.Setup(x => x.CreateBackendContext(It.IsAny<IPlatformGraphicsContext>())).Returns(backend.Object);
        using var services = new CompositorTestServices(renderInterface: platform.Object, graphics: graphics.Object);
        using var other = new EmbeddableControlRoot(new CompositorTestServices.TopLevelImpl(
            services.Compositor, new Size(100, 100)));
        other.Prepare();
        other.StartRendering();
        services.RunJobs();
        services.TopLevel.StopRendering();
        services.RunJobs();
        using var release = services.Renderer.CompositionTarget.RequestReleaseIfDisabled();
        services.RunJobs();
        if (cancel)
            release.Dispose();
        other.Renderer.CompositionTarget.RequestRedraw();
        services.RunJobs();
        services.TopLevel.StartRendering();
        services.RunJobs();
        backend.Verify(x => x.CreateRenderTarget(It.IsAny<IEnumerable<IPlatformRenderSurface>>()),
            Times.Exactly(cancel ? 2 : 3));
    }

    [Fact]
    public void Releasing_A_Disabled_Target_Does_Not_Recreate_A_Lost_Context_Until_There_Is_Work()
    {
        var graphics = new Mock<IPlatformGraphics>();
        var context = new Mock<IPlatformGraphicsContext>();
        graphics.SetupSequence(x => x.CreateContext()).Returns(context.Object).Returns(Mock.Of<IPlatformGraphicsContext>());
        using var services = new CompositorTestServices(graphics: graphics.Object);
        services.TopLevel.StopRendering();
        for (var i = 0; i < 20 && services.Timer.Tick != null; i++)
            services.RunJobs();
        Assert.Null(services.Timer.Tick);

        context.SetupGet(x => x.IsLost).Returns(true);
        using var release = services.Renderer.CompositionTarget.RequestReleaseIfDisabled();
        Assert.Null(services.Timer.Tick);
        graphics.Verify(x => x.CreateContext(), Times.Once);

        services.TopLevel.StartRendering();
        services.RunJobs();
        graphics.Verify(x => x.CreateContext(), Times.Exactly(2));
    }

    [Fact]
    public void Visuals_Removed_While_Rendering_Stopped_Are_Not_Kept_By_Renderer()
    {
        using var services = new CompositorCanvas();

        var kept = new Border
        {
            Background = Brushes.Red, Width = 20, Height = 10,
            [Canvas.LeftProperty] = 30, [Canvas.TopProperty] = 50
        };
        services.Canvas.Children.Add(kept);
        services.RunJobs();

        services.TopLevel.StopRendering();

        var removedChild = new Border { Background = Brushes.Blue };
        var removed = new Border
        {
            Child = removedChild, Width = 20, Height = 10,
            [Canvas.LeftProperty] = 100, [Canvas.TopProperty] = 50
        };
        services.Canvas.Children.Add(removed);
        kept.Background = Brushes.Green;
        services.RunJobs();

        Assert.True(services.Renderer.HasPendingUpdateForUnitTests(removed));
        Assert.True(services.Renderer.HasPendingUpdateForUnitTests(removedChild));

        services.Canvas.Children.Remove(removed);
        services.RunJobs();

        Assert.False(services.Renderer.HasPendingUpdateForUnitTests(removed));
        Assert.False(services.Renderer.HasPendingUpdateForUnitTests(removedChild));

        Assert.True(services.Renderer.HasPendingUpdateForUnitTests(kept));
        Assert.True(services.Renderer.HasPendingUpdateForUnitTests(services.Canvas));

        services.TopLevel.StartRendering();
        services.RunJobs();

        Assert.False(services.Renderer.HasPendingUpdateForUnitTests(kept));
        Assert.False(services.Renderer.HasPendingUpdateForUnitTests(services.Canvas));
        services.AssertHitTest(35, 55, null, kept);
        services.AssertHitTest(105, 55, null);
    }
}
