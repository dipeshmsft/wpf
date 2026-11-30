// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Input.StylusWisp;
using System.Windows.Interop;

namespace System.Windows.Input;

/// <summary>
///  Touch to mouse promotion across nested modal loops (dotnet/wpf#194). A touch that opens a
///  modal dialog (Window.ShowDialog) must not keep the dialog's touches from promoting to mouse.
/// </summary>
public sealed class WispTouchPromotionScopeTests
{
    private const int DialogTaps = 12;

    // The opening touch is still active when the dialog opens, e.g. its mouse down was buffered
    // while a manipulation was pending and replayed at touch up.
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void OpeningTouchStillActive_EveryDialogTapPromotes(bool left)
    {
        using PromotionFixture state = new();
        using TestStylusDevice opener = new(-1);
        using TestStylusDevice dialogTouch = new(-2);
        using FakeTablet tablet = new(state.Logic, opener);

        state.Activate(opener);
        Assert.True(opener.TouchDevice.IsPrimary);
        Assert.Same(opener, state.Logic.CurrentMousePromotionStylusDevice);
        Assert.True(state.Press(opener, left));

        ComponentDispatcher.PushModal();
        try
        {
            Assert.Null(state.Logic.CurrentMousePromotionStylusDevice);
            Assert.False(state.ShouldPromoteToMouse(opener));
            Assert.Equal(MouseButtonState.Released, state.Logic.GetMouseLeftOrRightButtonState(left));

            for (int tap = 0; tap < DialogTaps; tap++)
            {
                state.Activate(dialogTouch);
                Assert.True(dialogTouch.TouchDevice.IsPrimary, $"tap {tap}");
                Assert.Same(dialogTouch, state.Logic.CurrentMousePromotionStylusDevice);
                Assert.True(state.ShouldPromoteToMouse(dialogTouch), $"tap {tap}");
                Assert.False(state.ShouldPromoteToMouse(opener), $"tap {tap}");

                Assert.True(state.Press(dialogTouch, left), $"tap {tap}");
                Assert.Equal(Release(left), state.Up(dialogTouch));
                dialogTouch.TouchDevice.OnDeactivate();

                Assert.Null(state.Logic.CurrentMousePromotionStylusDevice);
                Assert.Equal(MouseButtonState.Released, state.Logic.GetMouseLeftOrRightButtonState(left));
            }
        }
        finally
        {
            ComponentDispatcher.PopModal();
        }

        // Back in the opener's level, which still holds its promotion and its pressed button.
        Assert.Same(opener, state.Logic.CurrentMousePromotionStylusDevice);
        Assert.True(state.ShouldPromoteToMouse(opener));
        Assert.Equal(MouseButtonState.Pressed, state.Logic.GetMouseLeftOrRightButtonState(left));

        Assert.Equal(Release(left), state.Up(opener));
        opener.TouchDevice.OnDeactivate();

        Assert.Null(state.Logic.CurrentMousePromotionStylusDevice);
        Assert.Equal(MouseButtonState.Released, state.Logic.GetMouseLeftOrRightButtonState(left));
        Assert.Equal(state.InitialActiveDeviceCount, StylusTouchDeviceBase.ActiveDeviceCount);
    }

    // The opening touch's mouse down was promoted while the finger was still down, and the finger is
    // lifted over the now disabled owner window while the dialog is open.
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void OpeningTouchLiftedOnDisabledWindow_DialogTapsPromote_StalePressReleasedOnClose(bool left)
    {
        using PromotionFixture state = new();
        using TestStylusDevice opener = new(-1);
        using TestStylusDevice dialogTouch = new(-2);
        using TestStylusDevice nextTouch = new(-3);
        using FakeTablet tablet = new(state.Logic, opener, dialogTouch, nextTouch);

        state.Activate(opener);
        Assert.True(state.Press(opener, left));

        ComponentDispatcher.PushModal();
        try
        {
            // The first dialog tap overlaps the opening touch.
            state.Activate(dialogTouch);
            Assert.True(dialogTouch.TouchDevice.IsPrimary);
            Assert.True(state.ShouldPromoteToMouse(dialogTouch));
            Assert.True(state.Press(dialogTouch, left));

            // What WispLogic does for a StylusUp reported to a disabled window.
            opener.ResetStateForStylusUp();
            opener.TouchDevice.OnDeactivate();

            // The opener's lift does not disturb the dialog's level.
            Assert.Same(dialogTouch, state.Logic.CurrentMousePromotionStylusDevice);
            Assert.Equal(MouseButtonState.Pressed, state.Logic.GetMouseLeftOrRightButtonState(left));
            Assert.Equal(Release(left), state.Up(dialogTouch));
            dialogTouch.TouchDevice.OnDeactivate();

            for (int tap = 0; tap < DialogTaps; tap++)
            {
                state.Activate(dialogTouch);
                Assert.True(dialogTouch.TouchDevice.IsPrimary, $"tap {tap}");
                Assert.True(state.ShouldPromoteToMouse(dialogTouch), $"tap {tap}");
                Assert.True(state.Press(dialogTouch, left), $"tap {tap}");
                Assert.Equal(Release(left), state.Up(dialogTouch));
                dialogTouch.TouchDevice.OnDeactivate();
            }
        }
        finally
        {
            ComponentDispatcher.PopModal();
        }

        // Nothing holds the press the opener promoted before the dialog opened.
        Assert.Null(state.Logic.CurrentMousePromotionStylusDevice);
        Assert.Equal(MouseButtonState.Released, state.Logic.GetMouseLeftOrRightButtonState(left));

        // The first touch after the dialog closed clicks.
        state.Activate(nextTouch);
        Assert.True(nextTouch.TouchDevice.IsPrimary);
        Assert.True(state.ShouldPromoteToMouse(nextTouch));
        Assert.True(state.Press(nextTouch, left));
        Assert.Equal(Release(left), state.Up(nextTouch));
        nextTouch.TouchDevice.OnDeactivate();

        Assert.Equal(state.InitialActiveDeviceCount, StylusTouchDeviceBase.ActiveDeviceCount);
    }

    [WpfFact]
    public void NestedModalLevels_RestoreOuterScopes()
    {
        using PromotionFixture state = new();
        using TestStylusDevice inner = new(-1);
        using TestStylusDevice outer = new(-2);
        WispLogic logic = state.Logic;
        Assert.Equal(1, logic.TouchPromotionScopeDepth);
        WispLogic.TouchPromotionScope baseScope = logic.CurrentTouchPromotionScope;

        ComponentDispatcher.PushModal();
        WispLogic.TouchPromotionScope first;
        try
        {
            Assert.Equal(2, logic.TouchPromotionScopeDepth);
            first = logic.CurrentTouchPromotionScope;
            Assert.NotSame(baseScope, first);

            state.Activate(outer);
            Assert.Same(first, outer.TouchDevice.PromotionScope);

            ComponentDispatcher.PushModal();
            try
            {
                Assert.Equal(3, logic.TouchPromotionScopeDepth);
                WispLogic.TouchPromotionScope second = logic.CurrentTouchPromotionScope;
                Assert.NotSame(first, second);
                Assert.Null(logic.CurrentMousePromotionStylusDevice);
                Assert.False(state.ShouldPromoteToMouse(outer));

                state.Activate(inner);
                Assert.Same(second, inner.TouchDevice.PromotionScope);
                Assert.True(inner.TouchDevice.IsPrimary);
                Assert.Equal(1, second.ActiveTouchCount);
                Assert.Equal(1, first.ActiveTouchCount);
            }
            finally
            {
                ComponentDispatcher.PopModal();
            }

            Assert.Equal(2, logic.TouchPromotionScopeDepth);
            Assert.Same(first, logic.CurrentTouchPromotionScope);
            Assert.Same(outer, logic.CurrentMousePromotionStylusDevice);
            Assert.True(state.ShouldPromoteToMouse(outer));

            // A touch left over from a closed level only updates its own scope.
            Assert.False(state.ShouldPromoteToMouse(inner));
            inner.TouchDevice.OnDeactivate();
            Assert.Equal(1, first.ActiveTouchCount);
            Assert.Same(outer, logic.CurrentMousePromotionStylusDevice);

            outer.TouchDevice.OnDeactivate();
            Assert.Equal(0, first.ActiveTouchCount);
            Assert.Null(logic.CurrentMousePromotionStylusDevice);
        }
        finally
        {
            ComponentDispatcher.PopModal();
        }

        Assert.Equal(1, logic.TouchPromotionScopeDepth);
        Assert.Same(baseScope, logic.CurrentTouchPromotionScope);
        Assert.Equal(0, baseScope.ActiveTouchCount);

        // Unbalanced pops never remove the base scope.
        ComponentDispatcher.PopModal();
        logic.OnModalPopped(null, EventArgs.Empty);
        Assert.Equal(1, logic.TouchPromotionScopeDepth);
        Assert.Same(baseScope, logic.CurrentTouchPromotionScope);
        Assert.Equal(state.InitialActiveDeviceCount, StylusTouchDeviceBase.ActiveDeviceCount);
    }

    private static RawMouseActions Press(bool left) =>
        left ? RawMouseActions.Button1Press : RawMouseActions.Button2Press;

    private static RawMouseActions Release(bool left) =>
        left ? RawMouseActions.Button1Release : RawMouseActions.Button2Release;

    // These contacts exercise bookkeeping only and have no tablet capable of native input.
    private sealed class TestStylusDevice(int id) : WispStylusDevice(null, "Modal touch", id, false, null)
    {
        internal override TabletDevice TabletDevice => null!;

        protected override void Dispose(bool disposing)
        {
            if (TouchDevice.IsActive)
            {
                TouchDevice.OnDeactivate();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    ///  Temporarily makes the given devices the only ones WispLogic enumerates through its tablets.
    /// </summary>
    private sealed class FakeTablet : IDisposable
    {
        private static readonly FieldInfo s_tabletDeviceCollection =
            typeof(WispLogic).GetField("_tabletDeviceCollection", PromotionFixture.PrivateInstance)!;
        private static readonly FieldInfo s_stylusDeviceCollection =
            typeof(WispTabletDevice).GetField("_stylusDeviceCollection", PromotionFixture.PrivateInstance)!;

        private readonly WispLogic _logic;
        private readonly object? _previous;

        internal FakeTablet(WispLogic logic, params TestStylusDevice[] devices)
        {
            _logic = logic;
            _previous = s_tabletDeviceCollection.GetValue(logic);

            var impl = (WispTabletDevice)RuntimeHelpers.GetUninitializedObject(typeof(WispTabletDevice));
            GC.SuppressFinalize(impl);
            s_stylusDeviceCollection.SetValue(impl, new StylusDeviceCollection(devices));

            var collection = (WispTabletDeviceCollection)RuntimeHelpers.GetUninitializedObject(typeof(WispTabletDeviceCollection));
            collection.TabletDevices = [new TabletDevice(impl)];
            s_tabletDeviceCollection.SetValue(logic, collection);
        }

        public void Dispose() => s_tabletDeviceCollection.SetValue(_logic, _previous);
    }

    private sealed class PromotionFixture : IDisposable
    {
        internal const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly MethodInfo s_shouldPromoteToMouse =
            typeof(WispLogic).GetMethod("ShouldPromoteToMouse", PrivateInstance)!;

        private readonly object? _previousPromotionOwner;
        private readonly MouseButtonState _leftBefore;
        private readonly MouseButtonState _rightBefore;

        internal PromotionFixture()
        {
            Logic = StylusLogic.GetCurrentStylusLogicAs<WispLogic>();
            Assert.False(ComponentDispatcher.IsThreadModal);
            InitialActiveDeviceCount = StylusTouchDeviceBase.ActiveDeviceCount;
            _previousPromotionOwner = Logic.CurrentMousePromotionStylusDevice;
            _leftBefore = Logic.GetMouseLeftOrRightButtonState(true);
            _rightBefore = Logic.GetMouseLeftOrRightButtonState(false);
            Logic.CurrentMousePromotionStylusDevice = null;
            Logic.UpdateMouseButtonState(RawMouseActions.Button1Release);
            Logic.UpdateMouseButtonState(RawMouseActions.Button2Release);
        }

        internal WispLogic Logic { get; }

        internal int InitialActiveDeviceCount { get; }

        internal void Activate(TestStylusDevice stylus) => stylus.TouchDevice.OnActivate();

        internal bool ShouldPromoteToMouse(TestStylusDevice stylus) =>
            (bool)s_shouldPromoteToMouse.Invoke(Logic, [stylus])!;

        // The bookkeeping WispStylusDevice.PlayBackCachedDownInputReport does for a promoted mouse down.
        internal bool Press(TestStylusDevice stylus, bool left)
        {
            Set(stylus, "_fLeftButtonDownTrigger", left);
            Set(stylus, "_promotedMouseState", MouseButtonState.Pressed);
            return Logic.UpdateMouseButtonState(WispTouchPromotionScopeTests.Press(left));
        }

        internal RawMouseActions Up(TestStylusDevice stylus) =>
            stylus.GetMouseActionsFromStylusEventAndPlaybackCachedDown(
                Stylus.StylusUpEvent, new StylusEventArgs(stylus.StylusDevice, 0));

        private static void Set(TestStylusDevice stylus, string field, object value) =>
            typeof(WispStylusDevice).GetField(field, PrivateInstance)!.SetValue(stylus, value);

        public void Dispose()
        {
            while (ComponentDispatcher.IsThreadModal)
            {
                ComponentDispatcher.PopModal();
            }

            Logic.CurrentMousePromotionStylusDevice = _previousPromotionOwner;
            Logic.UpdateMouseButtonState(_leftBefore == MouseButtonState.Pressed
                ? RawMouseActions.Button1Press : RawMouseActions.Button1Release);
            Logic.UpdateMouseButtonState(_rightBefore == MouseButtonState.Pressed
                ? RawMouseActions.Button2Press : RawMouseActions.Button2Release);
        }
    }
}
