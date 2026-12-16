using Godot;

namespace OpenWarfareRTS.Godot.Controls;

/// <summary>Local camera controls. Pan speeds are relative to the current view size or orbit distance.</summary>
internal sealed class CameraPreferences
{
    private readonly float _defaultSpeed;

    internal CameraPreferences(float defaultSpeed)
    {
        _defaultSpeed = KeyboardSpeed = EdgeSpeed = defaultSpeed;
    }

    internal float KeyboardSpeed { get; private set; }
    internal bool EdgeScroll { get; set; } = true;
    internal float EdgeSpeed { get; private set; }
    internal int EdgeWidth { get; private set; } = 12;
    internal float WheelSensitivity { get; private set; } = 1;
    internal bool ZoomToCursor { get; private set; } = true;
    internal bool InvertWheel { get; private set; }
    internal float RotationSensitivity { get; private set; } = 1;
    internal bool InvertRotation { get; private set; }
    internal bool InvertTilt { get; private set; }

    internal void Load(ConfigFile file)
    {
        float Number(string key, float fallback, float min, float max)
        {
            var value = file.GetValue("camera", key, fallback);
            if (value.VariantType is not (Variant.Type.Float or Variant.Type.Int)) return fallback;
            float number = value.AsSingle();
            return float.IsFinite(number) ? Math.Clamp(number, min, max) : fallback;
        }
        bool Flag(string key, bool fallback = false) => file.GetValue("camera", key, fallback).AsBool();

        KeyboardSpeed = Number("keyboard_speed", _defaultSpeed, .2f, 1.4f);
        EdgeScroll = Flag("edge_scroll", true);
        EdgeSpeed = Number("edge_speed", _defaultSpeed, .2f, 1.4f);
        EdgeWidth = Mathf.RoundToInt(Number("edge_width", 12, 2, 32));
        WheelSensitivity = Number("wheel_sensitivity", 1, .1f, 3);
        ZoomToCursor = Flag("zoom_to_cursor", true);
        InvertWheel = Flag("invert_wheel");
        RotationSensitivity = Number("rotation_sensitivity", 1, .1f, 3);
        InvertRotation = Flag("invert_rotation");
        InvertTilt = Flag("invert_tilt");
    }

    internal void Save(ConfigFile file)
    {
        file.SetValue("camera", "keyboard_speed", KeyboardSpeed);
        file.SetValue("camera", "edge_scroll", EdgeScroll);
        file.SetValue("camera", "edge_speed", EdgeSpeed);
        file.SetValue("camera", "edge_width", EdgeWidth);
        file.SetValue("camera", "wheel_sensitivity", WheelSensitivity);
        file.SetValue("camera", "zoom_to_cursor", ZoomToCursor);
        file.SetValue("camera", "invert_wheel", InvertWheel);
        file.SetValue("camera", "rotation_sensitivity", RotationSensitivity);
        file.SetValue("camera", "invert_rotation", InvertRotation);
        file.SetValue("camera", "invert_tilt", InvertTilt);
    }

    internal float ZoomFactor(InputEventMouseButton wheel)
    {
        // Some platforms report zero for a notch. Trackpads can send fractional steps.
        float steps = wheel.Factor > 0 && float.IsFinite(wheel.Factor) ? wheel.Factor : 1;
        bool zoomIn = (wheel.ButtonIndex == MouseButton.WheelUp) != InvertWheel;
        return Mathf.Pow(1.25f, (zoomIn ? -1 : 1) * WheelSensitivity * Math.Min(steps, 16));
    }

    internal Vector3 Orbit(Vector3 rotation, Vector2 motion)
    {
        var delta = motion * (.4f * RotationSensitivity);
        rotation.X = Math.Clamp(rotation.X + (InvertTilt ? -delta.Y : delta.Y), -80, -35);
        rotation.Y = Mathf.Wrap(rotation.Y + (InvertRotation ? delta.X : -delta.X), -180, 180);
        return rotation;
    }

    internal void AddSettings(VBoxContainer page, Action save)
    {
        page.AddThemeConstantOverride("separation", 3);
        HSlider Slider(string name, string key, float current, double min, double max, Action<float> change, bool pixels = false)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 10);
            page.AddChild(row);
            row.AddChild(new Label { Text = Loc.Text("settings." + key), CustomMinimumSize = new(204, 0) });
            var slider = new HSlider
            {
                Name = name, MinValue = min, MaxValue = max, Step = pixels ? 1 : .1, Value = current,
                CustomMinimumSize = new(120, 0), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, FocusMode = Control.FocusModeEnum.None
            };
            row.AddChild(slider);
            string Format(double value) => pixels ? Loc.Format("settings.pixels", (int)value) : $"{value:0.0}×";
            var label = new Label
            {
                Text = Format(slider.Value), HorizontalAlignment = HorizontalAlignment.Right,
                CustomMinimumSize = new(56, 0), Modulate = new("#90f5e5")
            };
            row.AddChild(label);
            slider.ValueChanged += value => { label.Text = Format(value); change((float)value); save(); };
            return slider;
        }

        CheckButton Toggle(string name, string key, bool current, Action<bool> change)
        {
            var button = MatchMenu.AddCheck(page, Loc.Text("settings." + key), current, value => { change(value); save(); });
            button.Name = name;
            return button;
        }

        Slider("KeyboardSpeed", "keyboard-speed", KeyboardSpeed, .2, 1.4, value => KeyboardSpeed = value);
        var edge = Toggle("EdgeScrolling", "edge-scrolling", EdgeScroll, value => EdgeScroll = value);
        var speed = Slider("EdgeSpeed", "camera-edge-speed", EdgeSpeed, .2, 1.4, value => EdgeSpeed = value);
        var width = Slider("EdgeWidth", "edge-width", EdgeWidth, 2, 32, value => EdgeWidth = (int)value, pixels: true);
        speed.Editable = width.Editable = EdgeScroll;
        edge.Toggled += enabled => speed.Editable = width.Editable = enabled;
        page.AddChild(new HSeparator());
        Slider("WheelSensitivity", "wheel-sensitivity", WheelSensitivity, .1, 3, value => WheelSensitivity = value);
        Toggle("ZoomToCursor", "zoom-to-cursor", ZoomToCursor, value => ZoomToCursor = value);
        Toggle("InvertWheel", "invert-wheel", InvertWheel, value => InvertWheel = value);
        page.AddChild(new HSeparator());
        Slider("RotationSensitivity", "rotation-sensitivity", RotationSensitivity, .1, 3, value => RotationSensitivity = value);
        Toggle("InvertRotation", "invert-rotation", InvertRotation, value => InvertRotation = value);
        Toggle("InvertTilt", "invert-tilt", InvertTilt, value => InvertTilt = value);
        var hint = new Label { Modulate = new("#aac4cb"), AutowrapMode = TextServer.AutowrapMode.WordSmart };
        hint.AddThemeFontSizeOverride("font_size", 14);
        page.AddChild(hint);
        page.VisibilityChanged += () => { if (page.IsVisibleInTree()) hint.Text = Loc.Text("settings.camera-gesture"); };
    }
}
