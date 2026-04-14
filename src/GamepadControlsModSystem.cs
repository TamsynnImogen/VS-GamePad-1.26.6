using System;
using System.Collections.Generic;
using System.Reflection;
using OpenTK.Mathematics;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;

namespace GamepadControls;

public sealed class GamepadControlsModSystem : ModSystem, IRenderer
{
    private const int MaxJoystickSlots = 16;
    private const int MaxTrackedButtons = 32;
    private const int MaxTrackedAxes = 16;
    private const float AxisDeadzone = 0.35f;
    private const int HotbarSlotCount = 10;
    private const int CrossButton = 0;
    private const int CircleButton = 1;
    private const int SquareButton = 2;
    private const int TriangleButton = 3;
    private const int L1Button = 4;
    private const int R1Button = 5;
    private const int OptionsButton = 7;
    private const int L3Button = 9;
    private const int R3Button = 10;
    private const int DpadUpButton = 11;
    private const int DpadDownButton = 13;
    private const int LeftStickXAxis = 0;
    private const int LeftStickYAxis = 1;
    private const int RightStickXAxis = 2;
    private const int RightStickYAxis = 3;
    private const int L2Axis = 4;
    private const int R2Axis = 5;
    private const float TriggerThreshold = 0.5f;
    private const float MousePixelsPerSecond = 900f;
    private const int SneakReleaseGraceMilliseconds = 150;
    private const int SprintReleaseGraceMilliseconds = 150;

    private ICoreClientAPI? clientApi;
    private long detectionListenerId;
    private float renderPollAccum;
    private bool announcedInitialScan;
    private int? connectedJoystickId;
    private bool connectedJoystickIsGamepad;
    private long lastSneakPressedMilliseconds;
    private long lastSprintPressedMilliseconds;
    private bool controllerForward;
    private bool controllerBackward;
    private bool controllerLeft;
    private bool controllerRight;
    private bool controllerJump;
    private bool controllerSneak;
    private bool controllerSprint;
    private bool controllerFloorSitting;
    private bool controllerLeftMouse;
    private bool controllerRightMouse;
    private bool hasGuiCursorPosition;
    private float guiCursorX;
    private float guiCursorY;
    private readonly bool[] previousButtons = new bool[MaxTrackedButtons];
    private readonly int[] previousAxisDirections = new int[MaxTrackedAxes];

    public double RenderOrder => 1.01;

    public int RenderRange => int.MaxValue;

    public override bool ShouldLoad(EnumAppSide side)
    {
        return side == EnumAppSide.Client;
    }

    public override void StartClientSide(ICoreClientAPI api)
    {
        clientApi = api;
        detectionListenerId = api.Event.RegisterGameTickListener(CheckForController, 1000, 1000);
        api.Event.RegisterRenderer(this, EnumRenderStage.Ortho, "gamepadcontrols");
    }

    public override void Dispose()
    {
        if (clientApi != null && detectionListenerId != 0)
        {
            clientApi.Event.UnregisterGameTickListener(detectionListenerId);
        }

        if (clientApi != null)
        {
            clientApi.Event.UnregisterRenderer(this, EnumRenderStage.Ortho);
        }
    }

    public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
    {
        renderPollAccum += deltaTime;

        if (renderPollAccum < 0.01f)
        {
            return;
        }

        float elapsed = renderPollAccum;
        renderPollAccum = 0;
        CheckControllerInput(elapsed);
    }

    private void CheckForController(float deltaTime)
    {
        if (clientApi == null)
        {
            return;
        }

        ControllerInfo? detected = FindController();

        if (detected == null)
        {
            if (!announcedInitialScan)
            {
                clientApi.ShowChatMessage("[Gamepad Controls] No gamepad controller found.");
                announcedInitialScan = true;
            }

            connectedJoystickId = null;
            connectedJoystickIsGamepad = false;
            ReleaseControllerControls();
            Array.Clear(previousButtons);
            Array.Clear(previousAxisDirections);
            return;
        }

        if (connectedJoystickId == detected.JoystickId)
        {
            announcedInitialScan = true;
            return;
        }

        connectedJoystickId = detected.JoystickId;
        connectedJoystickIsGamepad = detected.IsGamepad;
        announcedInitialScan = true;
        ReleaseControllerControls();
        Array.Clear(previousButtons);
        Array.Clear(previousAxisDirections);

        string type = detected.IsGamepad ? "gamepad" : "joystick";
        string name = string.IsNullOrWhiteSpace(detected.Name) ? "Unknown controller" : detected.Name;

        clientApi.ShowChatMessage($"[Gamepad Controls] Found {type}: {name}");
    }

    private void CheckControllerInput(float deltaTime)
    {
        if (clientApi == null || connectedJoystickId == null || !GLFW.JoystickPresent(connectedJoystickId.Value))
        {
            return;
        }

        if (connectedJoystickIsGamepad && TryCheckStandardGamepadInput(connectedJoystickId.Value, deltaTime))
        {
            return;
        }

        CheckRawJoystickInput(connectedJoystickId.Value);
    }

    private unsafe bool TryCheckStandardGamepadInput(int joystickId, float deltaTime)
    {
        if (clientApi == null || !GLFW.GetGamepadState(joystickId, out GamepadState state))
        {
            return false;
        }

        ApplyStandardGamepadControls(&state, deltaTime);
        CheckButtons(state.Buttons, 15, usePlayStationLabels: true);
        CheckAxes(state.Axes, 6, useGamepadLabels: true);

        return true;
    }

    private unsafe void ApplyStandardGamepadControls(GamepadState* state, float deltaTime)
    {
        if (clientApi == null)
        {
            return;
        }

        float leftX = state->Axes[LeftStickXAxis];
        float leftY = state->Axes[LeftStickYAxis];
        float rightX = state->Axes[RightStickXAxis];
        float rightY = state->Axes[RightStickYAxis];
        bool jump = state->Buttons[CrossButton] != 0;
        bool sprintButtonPressed = state->Buttons[L3Button] != 0;
        bool sneakButtonPressed = state->Buttons[R3Button] != 0;
        bool leftTriggerPressed = state->Axes[L2Axis] > TriggerThreshold;
        bool rightTriggerPressed = state->Axes[R2Axis] > TriggerThreshold;

        if (clientApi.World?.Player?.Entity is not EntityAgent entity)
        {
            ApplyGuiGamepadControls(rightX, rightY, rightTriggerPressed, leftTriggerPressed, deltaTime);
            return;
        }

        EntityControls controls = entity.Controls;

        if (!clientApi.Input.MouseGrabbed)
        {
            ReleaseMovementControls(controls);
            ApplyGuiGamepadControls(rightX, rightY, rightTriggerPressed, leftTriggerPressed, deltaTime);
            controls.Dirty = true;
            return;
        }

        if (sprintButtonPressed)
        {
            lastSprintPressedMilliseconds = clientApi.ElapsedMilliseconds;
        }

        if (sneakButtonPressed)
        {
            lastSneakPressedMilliseconds = clientApi.ElapsedMilliseconds;
        }

        bool sprint = sprintButtonPressed
            || clientApi.ElapsedMilliseconds - lastSprintPressedMilliseconds <= SprintReleaseGraceMilliseconds;

        bool sneak = sneakButtonPressed
            || clientApi.ElapsedMilliseconds - lastSneakPressedMilliseconds <= SneakReleaseGraceMilliseconds;

        ApplyMovementControls(controls, leftY < -AxisDeadzone, leftY > AxisDeadzone, leftX < -AxisDeadzone, leftX > AxisDeadzone, jump, sneak, sprint);
        ApplyMouseControls(controls, rightTriggerPressed, leftTriggerPressed);
        ApplyRightStickMouseMovement(rightX, rightY, deltaTime);
        hasGuiCursorPosition = false;
        controls.FloorSitting = controllerFloorSitting;
        controls.Dirty = true;
    }

    private void ApplyGuiGamepadControls(float rightX, float rightY, bool leftMouse, bool rightMouse, float deltaTime)
    {
        ApplyGuiCursorMovement(rightX, rightY, deltaTime);
        ApplyGuiLeftMouse(leftMouse);
        ApplyGuiRightMouse(rightMouse);
    }

    private void ApplyMovementControls(EntityControls controls, bool forward, bool backward, bool left, bool right, bool jump, bool sneak, bool sprint)
    {
        ApplyForward(controls, forward);
        ApplyBackward(controls, backward);
        ApplyLeft(controls, left);
        ApplyRight(controls, right);
        ApplyJump(controls, jump);
        ApplySneak(controls, sneak);
        ApplySprint(controls, sprint);
    }

    private void ApplyMouseControls(EntityControls controls, bool leftMouse, bool rightMouse)
    {
        ApplyLeftMouse(controls, leftMouse);
        ApplyRightMouse(controls, rightMouse);
    }

    private void ApplyRightStickMouseMovement(float axisX, float axisY, float deltaTime)
    {
        float mouseX = ApplyDeadzone(axisX);
        float mouseY = ApplyDeadzone(axisY);

        if (mouseX == 0 && mouseY == 0)
        {
            return;
        }

        float clampedDeltaTime = Math.Clamp(deltaTime, 0, 0.05f);
        int deltaX = (int)MathF.Round(mouseX * MousePixelsPerSecond * clampedDeltaTime);
        int deltaY = (int)MathF.Round(mouseY * MousePixelsPerSecond * clampedDeltaTime);

        if (deltaX == 0 && mouseX != 0)
        {
            deltaX = Math.Sign(mouseX);
        }

        if (deltaY == 0 && mouseY != 0)
        {
            deltaY = Math.Sign(mouseY);
        }

        AddMouseDelta(deltaX, deltaY);
    }

    private void ApplyGuiCursorMovement(float axisX, float axisY, float deltaTime)
    {
        if (clientApi == null)
        {
            return;
        }

        float mouseX = ApplyDeadzone(axisX);
        float mouseY = ApplyDeadzone(axisY);

        if (mouseX == 0 && mouseY == 0)
        {
            return;
        }

        float clampedDeltaTime = Math.Clamp(deltaTime, 0, 0.05f);
        float deltaX = mouseX * MousePixelsPerSecond * clampedDeltaTime;
        float deltaY = mouseY * MousePixelsPerSecond * clampedDeltaTime;
        object? game = GetFieldValue(clientApi, "game");

        if (!hasGuiCursorPosition)
        {
            guiCursorX = clientApi.Input.MouseX;
            guiCursorY = clientApi.Input.MouseY;
            hasGuiCursorPosition = true;
        }

        float maxX = Math.Max(0, clientApi.Render.FrameWidth - 1);
        float maxY = Math.Max(0, clientApi.Render.FrameHeight - 1);
        guiCursorX = Math.Clamp(guiCursorX + deltaX, 0, maxX);
        guiCursorY = Math.Clamp(guiCursorY + deltaY, 0, maxY);

        object? platform = GetFieldValue(game, "Platform");

        TrySetNativeWindowMousePosition(platform, guiCursorX, guiCursorY);
        TrySetMousePosition(platform, guiCursorX, guiCursorY);
        TrySetMousePosition(game, guiCursorX, guiCursorY);

        int roundedX = (int)MathF.Round(guiCursorX);
        int roundedY = (int)MathF.Round(guiCursorY);
        int roundedDeltaX = (int)MathF.Round(deltaX);
        int roundedDeltaY = (int)MathF.Round(deltaY);

        SetFieldValue(game, "MouseCurrentX", roundedX);
        SetFieldValue(game, "MouseCurrentY", roundedY);
        SetFieldValue(platform, "mouseX", guiCursorX);
        SetFieldValue(platform, "mouseY", guiCursorY);

        var mouseEvent = new MouseEvent(roundedX, roundedY, roundedDeltaX, roundedDeltaY);
        if (!DispatchMouseToOpenDialogs(game, "OnMouseMove", mouseEvent))
        {
            DispatchMouseToScreenManager(game, "OnMouseMove", mouseEvent);
        }
    }

    private void ApplyForward(EntityControls controls, bool active)
    {
        if (active)
        {
            controls.Forward = true;
        }
        else if (controllerForward)
        {
            controls.Forward = false;
        }

        controllerForward = active;
    }

    private void ApplyBackward(EntityControls controls, bool active)
    {
        if (active)
        {
            controls.Backward = true;
        }
        else if (controllerBackward)
        {
            controls.Backward = false;
        }

        controllerBackward = active;
    }

    private void ApplyLeft(EntityControls controls, bool active)
    {
        if (active)
        {
            controls.Left = true;
        }
        else if (controllerLeft)
        {
            controls.Left = false;
        }

        controllerLeft = active;
    }

    private void ApplyRight(EntityControls controls, bool active)
    {
        if (active)
        {
            controls.Right = true;
        }
        else if (controllerRight)
        {
            controls.Right = false;
        }

        controllerRight = active;
    }

    private void ApplyJump(EntityControls controls, bool active)
    {
        if (active)
        {
            controls.Jump = true;
        }
        else if (controllerJump)
        {
            controls.Jump = false;
        }

        controllerJump = active;
    }

    private void ApplySneak(EntityControls controls, bool active)
    {
        if (active)
        {
            controls.Sneak = true;
            controls.ShiftKey = true;
        }
        else if (controllerSneak)
        {
            controls.Sneak = false;
            controls.ShiftKey = false;
        }

        controllerSneak = active;
    }

    private void ApplySprint(EntityControls controls, bool active)
    {
        if (active)
        {
            controls.Sprint = true;
            controls.CtrlKey = true;
        }
        else if (controllerSprint)
        {
            controls.Sprint = false;
            controls.CtrlKey = false;
        }

        controllerSprint = active;
    }

    private void ApplyLeftMouse(EntityControls controls, bool active)
    {
        controls.LeftMouseDown = active;

        if (active != controllerLeftMouse)
        {
            clientApi?.ShowChatMessage($"[Gamepad Controls] R2 -> left mouse {(active ? "down" : "up")}");
            TriggerMouseButton(EnumMouseButton.Left, active);
            TriggerControllerAction(controls, EnumEntityAction.LeftMouseDown, active);
            TriggerControllerAction(controls, EnumEntityAction.InWorldLeftMouseDown, active);
        }

        controllerLeftMouse = active;
    }

    private void ApplyRightMouse(EntityControls controls, bool active)
    {
        controls.RightMouseDown = active;

        if (active != controllerRightMouse)
        {
            clientApi?.ShowChatMessage($"[Gamepad Controls] L2 -> right mouse {(active ? "down" : "up")}");
            TriggerMouseButton(EnumMouseButton.Right, active);
            TriggerControllerAction(controls, EnumEntityAction.RightMouseDown, active);
            TriggerControllerAction(controls, EnumEntityAction.InWorldRightMouseDown, active);
        }

        controllerRightMouse = active;
    }

    private void ApplyGuiLeftMouse(bool active)
    {
        if (active != controllerLeftMouse)
        {
            clientApi?.ShowChatMessage($"[Gamepad Controls] R2 -> left mouse {(active ? "down" : "up")}");
            TriggerMouseButton(EnumMouseButton.Left, active);
        }

        controllerLeftMouse = active;
    }

    private void ApplyGuiRightMouse(bool active)
    {
        if (active != controllerRightMouse)
        {
            clientApi?.ShowChatMessage($"[Gamepad Controls] L2 -> right mouse {(active ? "down" : "up")}");
            TriggerMouseButton(EnumMouseButton.Right, active);
        }

        controllerRightMouse = active;
    }

    private void TriggerMouseButton(EnumMouseButton button, bool pressed)
    {
        if (clientApi == null)
        {
            return;
        }

        int x = hasGuiCursorPosition ? (int)MathF.Round(guiCursorX) : clientApi.Input.MouseX;
        int y = hasGuiCursorPosition ? (int)MathF.Round(guiCursorY) : clientApi.Input.MouseY;

        if (CreateMouseEvent(button, x, y) is not MouseEvent mouseEvent)
        {
            return;
        }

        string methodName = pressed ? "TriggerMouseDown" : "TriggerMouseUp";
        object? game = GetFieldValue(clientApi, "game");
        bool invokedRaw = InvokeMouseMethod(game, pressed ? "OnMouseDownRaw" : "OnMouseUpRaw", mouseEvent);
        InvokeUpdateMouseButtonState(game, button, pressed);
        SetGameMouseButtonState(game, button, pressed);

        if (!clientApi.Input.MouseGrabbed)
        {
            string guiMethodName = pressed ? "OnMouseDown" : "OnMouseUp";
            if (!DispatchMouseToOpenDialogs(game, guiMethodName, mouseEvent))
            {
                DispatchMouseToScreenManager(game, guiMethodName, mouseEvent);
            }
        }

        if (!invokedRaw)
        {
            clientApi.Input.GetType()
                .GetMethod(methodName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?.Invoke(clientApi.Input, new[] { mouseEvent });
        }
    }

    private static bool InvokeMouseMethod(object? target, string methodName, object mouseEvent)
    {
        if (target == null)
        {
            return false;
        }

        MethodInfo? method = target.GetType().GetMethod(
            methodName,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            types: new[] { typeof(MouseEvent) },
            modifiers: null
        );

        if (method == null)
        {
            return false;
        }

        method.Invoke(target, new[] { mouseEvent });
        return true;
    }

    private static bool DispatchMouseToOpenDialogs(object? game, string methodName, MouseEvent mouseEvent)
    {
        List<object> openedDialogs = GetObjectList(GetFieldValue(game, "OpenedGuis"));

        for (int i = openedDialogs.Count - 1; i >= 0; i--)
        {
            if (InvokeMouseMethod(openedDialogs[i], methodName, mouseEvent) && IsMouseEventHandled(mouseEvent))
            {
                return true;
            }
        }

        return openedDialogs.Count > 0;
    }

    private static bool DispatchMouseToScreenManager(object? game, string methodName, MouseEvent mouseEvent)
    {
        object? screenManager = GetScreenManager(game);
        return InvokeMouseMethod(screenManager, methodName, mouseEvent);
    }

    private static object? GetScreenManager(object? game)
    {
        object? screenManager = GetFieldValueByTypeName(game, "ScreenManager");
        if (screenManager != null)
        {
            return screenManager;
        }

        return GetStaticFieldValue("Vintagestory.Client.ClientProgram", "screenManager");
    }

    private static bool IsMouseEventHandled(MouseEvent mouseEvent)
    {
        PropertyInfo? handledProperty = typeof(MouseEvent).GetProperty(
            "Handled",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
        );

        return handledProperty?.GetValue(mouseEvent) is true;
    }

    private static bool InvokeUpdateMouseButtonState(object? target, EnumMouseButton button, bool pressed)
    {
        if (target == null)
        {
            return false;
        }

        MethodInfo? method = target.GetType().GetMethod(
            "UpdateMouseButtonState",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            types: new[] { typeof(EnumMouseButton), typeof(bool) },
            modifiers: null
        );

        if (method == null)
        {
            return false;
        }

        method.Invoke(target, new object[] { button, pressed });
        return true;
    }

    private static void SetGameMouseButtonState(object? game, EnumMouseButton button, bool pressed)
    {
        SetMouseButtonState(GetFieldValue(game, "MouseStateRaw"), button, pressed);
        SetMouseButtonState(GetFieldValue(game, "InWorldMouseState"), button, pressed);
    }

    private static void SetMouseButtonState(object? state, EnumMouseButton button, bool pressed)
    {
        if (state == null)
        {
            return;
        }

        string? fieldName = button switch
        {
            EnumMouseButton.Left => "Left",
            EnumMouseButton.Right => "Right",
            EnumMouseButton.Middle => "Middle",
            _ => null
        };

        if (fieldName == null)
        {
            return;
        }

        GetField(state.GetType(), fieldName)?.SetValue(state, pressed);
    }

    private static bool TrySetMousePosition(object? target, float x, float y)
    {
        if (target == null)
        {
            return false;
        }

        MethodInfo? method = target.GetType().GetMethod(
            "SetMousePosition",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            types: new[] { typeof(float), typeof(float) },
            modifiers: null
        );

        if (method == null)
        {
            return false;
        }

        method.Invoke(target, new object[] { x, y });
        return true;
    }

    private static unsafe bool TrySetNativeWindowMousePosition(object? platform, float x, float y)
    {
        object? window = GetFieldValue(platform, "window");
        if (window is NativeWindow nativeWindow)
        {
            nativeWindow.MousePosition = new Vector2(x, y);
            GLFW.SetCursorPos(nativeWindow.WindowPtr, x, y);
            return true;
        }

        if (window == null)
        {
            return false;
        }

        PropertyInfo? mousePositionProperty = window.GetType().GetProperty(
            "MousePosition",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
        );

        if (mousePositionProperty?.CanWrite != true)
        {
            return false;
        }

        object? position = CreatePointValue(mousePositionProperty.PropertyType, x, y);
        if (position == null)
        {
            return false;
        }

        mousePositionProperty.SetValue(window, position);
        return true;
    }

    private static object? CreatePointValue(Type type, float x, float y)
    {
        ConstructorInfo? floatCtor = type.GetConstructor(new[] { typeof(float), typeof(float) });
        if (floatCtor != null)
        {
            return floatCtor.Invoke(new object[] { x, y });
        }

        ConstructorInfo? doubleCtor = type.GetConstructor(new[] { typeof(double), typeof(double) });
        if (doubleCtor != null)
        {
            return doubleCtor.Invoke(new object[] { (double)x, (double)y });
        }

        ConstructorInfo? intCtor = type.GetConstructor(new[] { typeof(int), typeof(int) });
        if (intCtor != null)
        {
            return intCtor.Invoke(new object[] { (int)MathF.Round(x), (int)MathF.Round(y) });
        }

        return null;
    }

    private void AddMouseDelta(int deltaX, int deltaY)
    {
        if (clientApi == null)
        {
            return;
        }

        object? game = GetFieldValue(clientApi, "game");
        if (game == null)
        {
            return;
        }

        AddFieldValue(game, "MouseDeltaX", deltaX);
        AddFieldValue(game, "MouseDeltaY", deltaY);
    }

    private static object? CreateMouseEvent(EnumMouseButton button, int x, int y)
    {
        foreach (ConstructorInfo ctor in typeof(MouseEvent).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            ParameterInfo[] parameters = ctor.GetParameters();
            if (!Array.Exists(parameters, p => p.ParameterType == typeof(EnumMouseButton)))
            {
                continue;
            }

            object[] args = Array.ConvertAll(parameters, p =>
                p.ParameterType == typeof(EnumMouseButton) ? (object)button :
                p.ParameterType == typeof(bool) ? (object)false :
                p.Name?.Equals("x", StringComparison.OrdinalIgnoreCase) == true ? (object)x :
                p.Name?.Equals("y", StringComparison.OrdinalIgnoreCase) == true ? (object)y :
                (object)0
            );

            return ctor.Invoke(args);
        }

        return null;
    }

    private static void TriggerControllerAction(EntityControls controls, EnumEntityAction action, bool active)
    {
        if (controls.OnAction == null)
        {
            return;
        }

        EnumHandling handling = EnumHandling.PassThrough;
        controls.OnAction(action, active, ref handling);
    }

    private void ReleaseMovementControls(EntityControls controls)
    {
        if (controllerForward) controls.Forward = false;
        if (controllerBackward) controls.Backward = false;
        if (controllerLeft) controls.Left = false;
        if (controllerRight) controls.Right = false;
        if (controllerJump) controls.Jump = false;
        if (controllerSneak)
        {
            controls.Sneak = false;
            controls.ShiftKey = false;
        }
        if (controllerSprint)
        {
            controls.Sprint = false;
            controls.CtrlKey = false;
        }

        controllerForward = false;
        controllerBackward = false;
        controllerLeft = false;
        controllerRight = false;
        controllerJump = false;
        controllerSneak = false;
        controllerSprint = false;
    }

    private void ReleaseControllerControls()
    {
        if (clientApi?.World?.Player?.Entity is not EntityAgent entity)
        {
            controllerForward = false;
            controllerBackward = false;
            controllerLeft = false;
            controllerRight = false;
            controllerJump = false;
            controllerSneak = false;
            controllerSprint = false;
            controllerFloorSitting = false;
            controllerLeftMouse = false;
            controllerRightMouse = false;
            return;
        }

        EntityControls controls = entity.Controls;

        ReleaseMovementControls(controls);
        if (controllerFloorSitting)
        {
            controls.FloorSitting = false;
        }
        if (controllerLeftMouse)
        {
            controls.LeftMouseDown = false;
            TriggerMouseButton(EnumMouseButton.Left, pressed: false);
            TriggerControllerAction(controls, EnumEntityAction.LeftMouseDown, active: false);
            TriggerControllerAction(controls, EnumEntityAction.InWorldLeftMouseDown, active: false);
        }
        if (controllerRightMouse)
        {
            controls.RightMouseDown = false;
            TriggerMouseButton(EnumMouseButton.Right, pressed: false);
            TriggerControllerAction(controls, EnumEntityAction.RightMouseDown, active: false);
            TriggerControllerAction(controls, EnumEntityAction.InWorldRightMouseDown, active: false);
        }

        controllerFloorSitting = false;
        controllerLeftMouse = false;
        controllerRightMouse = false;
        controls.Dirty = true;
    }

    private static float ApplyDeadzone(float value)
    {
        return Math.Abs(value) >= AxisDeadzone ? value : 0;
    }

    private void CheckRawJoystickInput(int joystickId)
    {
        if (clientApi == null)
        {
            return;
        }

        ReadOnlySpan<JoystickInputAction> buttons = GLFW.GetJoystickButtons(joystickId);
        int count = Math.Min(buttons.Length, previousButtons.Length);

        for (int i = 0; i < count; i++)
        {
            bool isPressed = buttons[i] == JoystickInputAction.Press;

            if (isPressed == previousButtons[i])
            {
                continue;
            }

            previousButtons[i] = isPressed;
            if (isPressed)
            {
                clientApi.ShowChatMessage($"[Gamepad Controls] Raw button {i} pressed");
            }
        }

        ReadOnlySpan<float> axes = GLFW.GetJoystickAxes(joystickId);
        int axisCount = Math.Min(axes.Length, previousAxisDirections.Length);

        for (int i = 0; i < axisCount; i++)
        {
            CheckAxis(i, axes[i], useGamepadLabels: false);
        }
    }

    private unsafe void CheckButtons(byte* buttons, int buttonCount, bool usePlayStationLabels)
    {
        if (clientApi == null)
        {
            return;
        }

        int count = Math.Min(buttonCount, previousButtons.Length);

        for (int i = 0; i < count; i++)
        {
            bool isPressed = buttons[i] != 0;

            if (isPressed == previousButtons[i])
            {
                continue;
            }

            previousButtons[i] = isPressed;

            if (isPressed)
            {
                string label = usePlayStationLabels ? GetPlayStationButtonName(i) : $"Button {i}";
                clientApi.ShowChatMessage($"[Gamepad Controls] Button {i} ({label}) pressed");

                if (usePlayStationLabels)
                {
                    HandleStandardButtonPress(i);
                }
            }
        }
    }

    private void HandleStandardButtonPress(int buttonIndex)
    {
        if (buttonIndex == TriangleButton)
        {
            ToggleInventoryDialogs();
            return;
        }

        if (buttonIndex == SquareButton)
        {
            DropActiveHotbarItem();
            return;
        }

        if (buttonIndex == CircleButton)
        {
            ToggleFloorSitting();
            return;
        }

        if (buttonIndex == L1Button)
        {
            CycleHotbarSlot(-1);
            return;
        }

        if (buttonIndex == R1Button)
        {
            CycleHotbarSlot(1);
            return;
        }

        if (buttonIndex == OptionsButton)
        {
            TriggerEscapeKey();
            return;
        }

        if (buttonIndex == DpadUpButton)
        {
            CycleCameraMode();
            return;
        }

        if (buttonIndex == DpadDownButton)
        {
            TakeScreenshot();
        }
    }

    private void DropActiveHotbarItem()
    {
        ItemSlot? slot = clientApi?.World?.Player?.InventoryManager.ActiveHotbarSlot;

        if (slot == null || slot.Empty)
        {
            return;
        }

        clientApi?.World.Player.InventoryManager.DropItem(slot, fullStack: false);
    }

    private void CycleHotbarSlot(int direction)
    {
        if (clientApi == null)
        {
            return;
        }

        IPlayerInventoryManager inventoryManager = clientApi.World.Player.InventoryManager;
        int slotCount = GetHotbarSlotCount(inventoryManager);
        if (slotCount <= 0)
        {
            return;
        }

        int currentSlot = inventoryManager.ActiveHotbarSlotNumber;
        if (currentSlot < 0 || currentSlot >= HotbarSlotCount)
        {
            currentSlot = direction > 0 ? HotbarSlotCount - 1 : 0;
        }

        int nextSlot = (currentSlot + direction) % slotCount;
        if (nextSlot < 0)
        {
            nextSlot += slotCount;
        }

        inventoryManager.ActiveHotbarSlotNumber = nextSlot;
        inventoryManager.BroadcastHotbarSlot();
    }

    private static int GetHotbarSlotCount(IPlayerInventoryManager inventoryManager)
    {
        return HotbarSlotCount;
    }

    private void CycleCameraMode()
    {
        if (clientApi == null)
        {
            return;
        }

        EnumCameraMode currentMode = clientApi.World.Player.CameraMode;
        EnumCameraMode nextMode = currentMode switch
        {
            EnumCameraMode.FirstPerson => EnumCameraMode.ThirdPerson,
            EnumCameraMode.ThirdPerson => EnumCameraMode.Overhead,
            _ => EnumCameraMode.FirstPerson
        };

        object? game = GetFieldValue(clientApi, "game");
        object? mainCamera = GetFieldValue(game, "MainCamera");

        if (mainCamera == null)
        {
            clientApi.ShowChatMessage("[Gamepad Controls] Could not find main camera.");
            return;
        }

        MethodInfo? setModeMethod = mainCamera.GetType().GetMethod(
            "SetMode",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            types: new[] { typeof(EnumCameraMode) },
            modifiers: null
        );

        if (setModeMethod != null)
        {
            setModeMethod.Invoke(mainCamera, new object[] { nextMode });
            return;
        }

        FieldInfo? cameraModeField = GetField(mainCamera.GetType(), "CameraMode");
        if (cameraModeField != null)
        {
            cameraModeField.SetValue(mainCamera, nextMode);
            return;
        }

        clientApi.ShowChatMessage("[Gamepad Controls] Could not set camera mode.");
    }

    private void TakeScreenshot()
    {
        if (clientApi == null)
        {
            return;
        }

        object? game = GetFieldValue(clientApi, "game");
        object? screenshotSystem = GetClientSystemByTypeName(game, "SystemScreenshot");

        if (screenshotSystem == null)
        {
            clientApi.ShowChatMessage("[Gamepad Controls] Could not find screenshot system.");
            return;
        }

        bool didSet = SetFieldValue(screenshotSystem, "takeScreenshot", true);
        SetFieldValue(screenshotSystem, "doTakeMegaScreenshot", 0);

        if (!didSet)
        {
            clientApi.ShowChatMessage("[Gamepad Controls] Could not trigger screenshot.");
        }
    }

    private void ToggleFloorSitting()
    {
        if (clientApi?.World?.Player?.Entity is not EntityAgent entity)
        {
            return;
        }

        EntityControls controls = entity.Controls;
        controllerFloorSitting = !controllerFloorSitting;
        controls.FloorSitting = controllerFloorSitting;
        controls.Dirty = true;
    }

    private void ToggleInventoryDialogs()
    {
        object? game = GetFieldValue(clientApi, "game");
        if (TryCloseOpenDialogsByTypeName(game, "GuiDialogInventory", "GuiDialogCharacter", "GuiDialogBlockEntityInventory", "GuiDialogBlockEntity"))
        {
            return;
        }

        TriggerHotKeys("inventory", "character");
    }

    private void TriggerHotKeys(params string[] codeOrNameTerms)
    {
        if (clientApi == null)
        {
            return;
        }

        bool triggeredAny = false;

        foreach (HotKey hotKey in clientApi.Input.HotKeys.Values)
        {
            if (hotKey.Handler == null || !MatchesAnyTerm(hotKey, codeOrNameTerms))
            {
                continue;
            }

            hotKey.Handler(hotKey.CurrentMapping);
            triggeredAny = true;
        }

        if (!triggeredAny)
        {
            clientApi.ShowChatMessage($"[Gamepad Controls] No hotkey found for: {string.Join(", ", codeOrNameTerms)}");
        }
    }

    private void TriggerHotKeyByCode(string code)
    {
        if (clientApi == null)
        {
            return;
        }

        HotKey hotKey = clientApi.Input.GetHotKeyByCode(code);

        if (hotKey?.Handler == null)
        {
            clientApi.ShowChatMessage($"[Gamepad Controls] No hotkey found for: {code}");
            return;
        }

        hotKey.Handler(hotKey.CurrentMapping);
    }

    private void TriggerHotKeyByKey(GlKeys key, string fallbackCode)
    {
        if (clientApi == null)
        {
            return;
        }

        int glKeyCode = (int)key;
        int convertedKeyCode = ConvertGlKey(key);

        bool triggeredAny = TriggerHotKeyByKeyCode(convertedKeyCode);

        if (!triggeredAny && convertedKeyCode != glKeyCode)
        {
            triggeredAny = TriggerHotKeyByKeyCode(glKeyCode);
        }

        if (!triggeredAny)
        {
            TriggerHotKeyByCode(fallbackCode);
        }
    }

    private void TriggerEscapeKey()
    {
        if (clientApi == null)
        {
            return;
        }

        object? game = GetFieldValue(clientApi, "game");
        if (TryCloseTopOpenDialog(game) || TryToggleEscapeMenu(game))
        {
            return;
        }

        TriggerRawEscapeKey(game);
    }

    private void TriggerRawEscapeKey(object? game)
    {
        if (clientApi == null)
        {
            return;
        }

        int keyCode = ConvertGlKey(GlKeys.Escape);
        var keyEvent = new KeyEvent
        {
            KeyCode = keyCode
        };

        object? runningGameScreen = GetFieldValue(game, "ScreenRunningGame");

        InvokeKeyMethod(runningGameScreen, "OnKeyDown", keyEvent);
        InvokeKeyMethod(clientApi.Event, "TriggerKeyDown", keyEvent);
        InvokeKeyMethod(clientApi.Input, "TriggerKeyDown", keyEvent);

        InvokeKeyMethod(runningGameScreen, "OnKeyUp", keyEvent);
        InvokeKeyMethod(clientApi.Event, "TriggerKeyUp", keyEvent);
        InvokeKeyMethod(clientApi.Input, "TriggerKeyUp", keyEvent);
    }

    private static bool TryCloseTopOpenDialog(object? game)
    {
        List<object> openedDialogs = GetObjectList(GetFieldValue(game, "OpenedGuis"));

        for (int i = openedDialogs.Count - 1; i >= 0; i--)
        {
            if (InvokeBooleanMethod(openedDialogs[i], "OnEscapePressed"))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryToggleEscapeMenu(object? game)
    {
        object? escapeMenu = FindDialogByTypeName(game, "GuiDialogEscapeMenu");
        if (escapeMenu == null)
        {
            return false;
        }

        string methodName = InvokeBooleanMethod(escapeMenu, "IsOpened") ? "TryClose" : "TryOpen";
        return InvokeBooleanMethod(escapeMenu, methodName);
    }

    private static bool TryCloseOpenDialogsByTypeName(object? game, params string[] typeNames)
    {
        List<object> openedDialogs = GetObjectList(GetFieldValue(game, "OpenedGuis"));
        bool closedAny = false;

        for (int i = openedDialogs.Count - 1; i >= 0; i--)
        {
            object dialog = openedDialogs[i];
            string dialogTypeName = dialog.GetType().Name;

            foreach (string typeName in typeNames)
            {
                if (!string.Equals(dialogTypeName, typeName, StringComparison.Ordinal))
                {
                    continue;
                }

                if (InvokeBooleanMethod(dialog, "TryClose") || InvokeBooleanMethod(dialog, "OnEscapePressed"))
                {
                    closedAny = true;
                    break;
                }
            }
        }

        return closedAny;
    }

    private static object? FindDialogByTypeName(object? game, string typeName)
    {
        foreach (object dialog in GetObjectList(GetFieldValue(game, "LoadedGuis")))
        {
            if (dialog.GetType().Name == typeName)
            {
                return dialog;
            }
        }

        foreach (object dialog in GetObjectList(GetFieldValue(game, "OpenedGuis")))
        {
            if (dialog.GetType().Name == typeName)
            {
                return dialog;
            }
        }

        return null;
    }

    private static List<object> GetObjectList(object? value)
    {
        var objects = new List<object>();
        if (value is not System.Collections.IEnumerable enumerable)
        {
            return objects;
        }

        foreach (object? item in enumerable)
        {
            if (item != null)
            {
                objects.Add(item);
            }
        }

        return objects;
    }

    private static bool InvokeBooleanMethod(object target, string methodName)
    {
        MethodInfo? method = target.GetType().GetMethod(
            methodName,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            types: Type.EmptyTypes,
            modifiers: null
        );

        return method?.Invoke(target, Array.Empty<object>()) is true;
    }

    private static int ConvertGlKey(GlKeys key)
    {
        int glKeyCode = (int)key;
        return glKeyCode >= 0 && glKeyCode < KeyConverter.GlKeysToNew.Length
            ? KeyConverter.GlKeysToNew[glKeyCode]
            : glKeyCode;
    }

    private static bool InvokeKeyMethod(object? target, string methodName, KeyEvent keyEvent)
    {
        if (target == null)
        {
            return false;
        }

        MethodInfo? method = target.GetType().GetMethod(
            methodName,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            types: new[] { typeof(KeyEvent) },
            modifiers: null
        );

        if (method == null)
        {
            return false;
        }

        method.Invoke(target, new object[] { keyEvent });
        return true;
    }

    private bool TriggerHotKeyByKeyCode(int keyCode)
    {
        if (clientApi == null)
        {
            return false;
        }

        bool triggeredAny = false;
        foreach (HotKey hotKey in clientApi.Input.HotKeys.Values)
        {
            if (hotKey.CurrentMapping?.KeyCode != keyCode)
            {
                continue;
            }

            var keyEvent = new KeyEvent
            {
                KeyCode = keyCode
            };

            triggeredAny |= hotKey.DidPress(keyEvent, clientApi.World, clientApi.World.Player, allowCharacterControls: true);
        }

        return triggeredAny;
    }

    private static object? GetFieldValue(object? instance, string fieldName)
    {
        if (instance == null)
        {
            return null;
        }

        return GetField(instance.GetType(), fieldName)?.GetValue(instance);
    }

    private static object? GetFieldValueByTypeName(object? instance, string typeName)
    {
        if (instance == null)
        {
            return null;
        }

        for (Type? currentType = instance.GetType(); currentType != null; currentType = currentType.BaseType)
        {
            foreach (FieldInfo field in currentType.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (field.FieldType.Name == typeName)
                {
                    return field.GetValue(instance);
                }
            }
        }

        return null;
    }

    private static object? GetStaticFieldValue(string typeName, string fieldName)
    {
        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type? type = assembly.GetType(typeName);
            if (type == null)
            {
                continue;
            }

            FieldInfo? field = type.GetField(fieldName, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (field != null)
            {
                return field.GetValue(null);
            }
        }

        return null;
    }

    private static bool SetFieldValue(object? instance, string fieldName, object value)
    {
        if (instance == null)
        {
            return false;
        }

        FieldInfo? field = GetField(instance.GetType(), fieldName);
        if (field == null)
        {
            return false;
        }

        field.SetValue(instance, value);
        return true;
    }

    private static bool AddFieldValue(object? instance, string fieldName, double value)
    {
        if (instance == null)
        {
            return false;
        }

        FieldInfo? field = GetField(instance.GetType(), fieldName);
        if (field == null)
        {
            return false;
        }

        object? currentValue = field.GetValue(instance);
        if (currentValue is double currentDouble)
        {
            field.SetValue(instance, currentDouble + value);
            return true;
        }

        if (currentValue is float currentFloat)
        {
            field.SetValue(instance, currentFloat + (float)value);
            return true;
        }

        return false;
    }

    private static object? GetClientSystemByTypeName(object? game, string typeName)
    {
        if (GetFieldValue(game, "clientSystems") is not Array clientSystems)
        {
            return null;
        }

        foreach (object? clientSystem in clientSystems)
        {
            if (clientSystem?.GetType().Name == typeName)
            {
                return clientSystem;
            }
        }

        return null;
    }

    private static FieldInfo? GetField(Type type, string fieldName)
    {
        for (Type? currentType = type; currentType != null; currentType = currentType.BaseType)
        {
            FieldInfo? field = currentType.GetField(fieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (field != null)
            {
                return field;
            }
        }

        return null;
    }

    private static bool MatchesAnyTerm(HotKey hotKey, string[] terms)
    {
        foreach (string term in terms)
        {
            if (hotKey.Code.Contains(term, StringComparison.OrdinalIgnoreCase)
                || hotKey.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private unsafe void CheckAxes(float* axes, int axisCount, bool useGamepadLabels)
    {
        int count = Math.Min(axisCount, previousAxisDirections.Length);

        for (int i = 0; i < count; i++)
        {
            CheckAxis(i, axes[i], useGamepadLabels);
        }
    }

    private void CheckAxis(int index, float value, bool useGamepadLabels)
    {
        if (clientApi == null)
        {
            return;
        }

        int direction = Math.Abs(value) >= AxisDeadzone ? Math.Sign(value) : 0;

        if (direction == previousAxisDirections[index])
        {
            return;
        }

        previousAxisDirections[index] = direction;

        if (direction == 0)
        {
            return;
        }

        string label = useGamepadLabels ? GetGamepadAxisName(index) : $"Raw axis {index}";
        string directionName = direction > 0 ? "positive" : "negative";
        clientApi.ShowChatMessage($"[Gamepad Controls] Axis {index} ({label}) {directionName} {value:0.00}");
    }

    private static ControllerInfo? FindController()
    {
        for (int joystickId = 0; joystickId < MaxJoystickSlots; joystickId++)
        {
            if (!GLFW.JoystickPresent(joystickId))
            {
                continue;
            }

            bool isGamepad = GLFW.JoystickIsGamepad(joystickId);
            string? name = isGamepad ? GLFW.GetGamepadName(joystickId) : GLFW.GetJoystickName(joystickId);

            return new ControllerInfo(joystickId, isGamepad, name);
        }

        return null;
    }

    private sealed record ControllerInfo(int JoystickId, bool IsGamepad, string? Name);

    private static string GetPlayStationButtonName(int index)
    {
        return index switch
        {
            0 => "Cross",
            1 => "Circle",
            2 => "Square",
            3 => "Triangle",
            4 => "L1",
            5 => "R1",
            6 => "Share",
            7 => "Options",
            8 => "PS",
            9 => "L3",
            10 => "R3",
            11 => "D-pad Up",
            12 => "D-pad Right",
            13 => "D-pad Down",
            14 => "D-pad Left",
            _ => $"Button {index}"
        };
    }

    private static string GetGamepadAxisName(int index)
    {
        return index switch
        {
            0 => "Left stick X",
            1 => "Left stick Y",
            2 => "Right stick X",
            3 => "Right stick Y",
            4 => "L2",
            5 => "R2",
            _ => $"Axis {index}"
        };
    }
}
