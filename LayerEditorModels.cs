using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;

namespace lifeviz;

internal enum LayerEditorSourceKind
{
    Window,
    Webcam,
    File,
    ColorPlane,
    VideoSequence,
    MoviePlaylist,
    AutoClip,
    Group,
    SimGroup,
    Youtube,
    ProjectM,
    MilkDrop3
}

internal enum LayerSwitcherChildState
{
    None,
    Unavailable,
    Available,
    Live
}

internal enum LayerEditorSimulationItemKind
{
    Layer,
    Group
}

internal enum LayerEditorSimulationLayerType
{
    Life,
    PixelSort,
    Datamosh,
    FluidInk,
    TimeDisplacement,
    ReactionDiffusion,
    FeedbackKaleidoscope,
    ParticleErosion,
    RippleField,
    ChromaticMemory,
    ContourCurrent,
    Faultline,
    MagnetChoir,
    Stampede,
    InkTrap,
    EdgeDetect
}

internal sealed class LayerEditorOption
{
    public LayerEditorOption(string value, string label, bool isEnabled = true)
    {
        Value = value;
        Label = label;
        IsEnabled = isEnabled;
    }

    public string Value { get; }
    public string Label { get; }
    public bool IsEnabled { get; }

    public override string ToString() => Label;
}

internal static class LayerEditorOptions
{
    public const double MinimumLayerScale = 0.1;
    public const double MaximumLayerScale = 4.0;
    public const double DefaultLayerScale = 1.0;
    public const double LayerScaleCenterSnapDistance = 0.04;

    public static double NormalizeLayerScale(double scale)
    {
        if (double.IsNaN(scale) || double.IsInfinity(scale))
        {
            return DefaultLayerScale;
        }

        return Math.Clamp(scale, MinimumLayerScale, MaximumLayerScale);
    }

    public static double LayerScaleToSliderPosition(double scale)
    {
        scale = NormalizeLayerScale(scale);
        return scale <= DefaultLayerScale
            ? (scale - DefaultLayerScale) / (DefaultLayerScale - MinimumLayerScale)
            : (scale - DefaultLayerScale) / (MaximumLayerScale - DefaultLayerScale);
    }

    public static double SliderPositionToLayerScale(double position, bool snapToCenter = true)
    {
        position = Math.Clamp(position, -1.0, 1.0);
        if (snapToCenter && Math.Abs(position) <= LayerScaleCenterSnapDistance)
        {
            return DefaultLayerScale;
        }

        double scale = position <= 0
            ? DefaultLayerScale + (position * (DefaultLayerScale - MinimumLayerScale))
            : DefaultLayerScale + (position * (MaximumLayerScale - DefaultLayerScale));
        return NormalizeLayerScale(scale);
    }

    public static readonly IReadOnlyList<int> SimulationHeightPresets = new[]
    {
        144, 240, 480, 720, 1080, 1440, 2160
    };

    public static readonly IReadOnlyList<LayerEditorOption> SimulationLifeModes = new[]
    {
        new LayerEditorOption("NaiveGrayscale", "Naive Grayscale"),
        new LayerEditorOption("RgbChannels", "RGB Channel Bins"),
        new LayerEditorOption("Bitwise", "Bitwise RGB")
    };

    public static readonly IReadOnlyList<LayerEditorOption> SimulationBinningModes = new[]
    {
        new LayerEditorOption("Fill", "Fill"),
        new LayerEditorOption("Binary", "Binary")
    };

    public static readonly IReadOnlyList<LayerEditorOption> BlendModes = new[]
    {
        new LayerEditorOption("Additive", "Additive"),
        new LayerEditorOption("Normal", "Normal"),
        new LayerEditorOption("Multiply", "Multiply"),
        new LayerEditorOption("Screen", "Screen"),
        new LayerEditorOption("Overlay", "Overlay"),
        new LayerEditorOption("Lighten", "Lighten"),
        new LayerEditorOption("Darken", "Darken"),
        new LayerEditorOption("Subtractive", "Subtractive")
    };

    public static readonly IReadOnlyList<LayerEditorOption> AutoClipOverrideBlendModes = new[]
    {
        new LayerEditorOption("Inherit", "Inherit layer"),
        new LayerEditorOption("Additive", "Additive"),
        new LayerEditorOption("Normal", "Normal"),
        new LayerEditorOption("Multiply", "Multiply"),
        new LayerEditorOption("Screen", "Screen"),
        new LayerEditorOption("Overlay", "Overlay"),
        new LayerEditorOption("Lighten", "Lighten"),
        new LayerEditorOption("Darken", "Darken"),
        new LayerEditorOption("Subtractive", "Subtractive")
    };

    public static readonly IReadOnlyList<LayerEditorOption> AutoClipKeyModes = new[]
    {
        new LayerEditorOption("Inherit", "Inherit layer"),
        new LayerEditorOption("Enabled", "Enabled"),
        new LayerEditorOption("Disabled", "Disabled")
    };

    public static readonly IReadOnlyList<LayerEditorOption> FitModes = new[]
    {
        new LayerEditorOption("Fit", "Fit"),
        new LayerEditorOption("Fill", "Fill"),
        new LayerEditorOption("Stretch", "Stretch"),
        new LayerEditorOption("Center", "Center"),
        new LayerEditorOption("Tile", "Tile"),
        new LayerEditorOption("Span", "Span")
    };

    public static readonly IReadOnlyList<LayerEditorOption> AnimationTypes = new[]
    {
        new LayerEditorOption("ZoomIn", "Zoom In"),
        new LayerEditorOption("Translate", "Translate"),
        new LayerEditorOption("Rotate", "Rotate"),
        new LayerEditorOption("DvdBounce", "DVD Bounce"),
        new LayerEditorOption("BeatShake", "Beat Shake"),
        new LayerEditorOption("AudioGranular", "Audio Granular"),
        new LayerEditorOption("Fade", "Fade")
    };

    public static readonly IReadOnlyList<LayerEditorOption> AnimationLoops = new[]
    {
        new LayerEditorOption("Forward", "Forward"),
        new LayerEditorOption("PingPong", "Reverse")
    };

    public static readonly IReadOnlyList<LayerEditorOption> AnimationSpeeds = new[]
    {
        new LayerEditorOption("Eighth", "1/8x"),
        new LayerEditorOption("Quarter", "1/4x"),
        new LayerEditorOption("Half", "1/2x"),
        new LayerEditorOption("Normal", "1x"),
        new LayerEditorOption("Double", "2x"),
        new LayerEditorOption("Quadruple", "4x"),
        new LayerEditorOption("Octuple", "8x")
    };

    public static readonly IReadOnlyList<LayerEditorOption> TranslateDirections = new[]
    {
        new LayerEditorOption("Up", "Up"),
        new LayerEditorOption("Down", "Down"),
        new LayerEditorOption("Left", "Left"),
        new LayerEditorOption("Right", "Right")
    };

    public static readonly IReadOnlyList<LayerEditorOption> RotationDirections = new[]
    {
        new LayerEditorOption("Clockwise", "Clockwise"),
        new LayerEditorOption("CounterClockwise", "Counterclockwise")
    };

    public static readonly IReadOnlyList<LayerEditorOption> SimulationInputFunctions = new[]
    {
        new LayerEditorOption("Direct", "Direct (y = x)"),
        new LayerEditorOption("Inverse", "Inverse (y = 1 - x)")
    };

    public static readonly IReadOnlyList<LayerEditorOption> SimulationInjectionModes = new[]
    {
        new LayerEditorOption("Threshold", "Threshold"),
        new LayerEditorOption("RandomPulse", "Random Pulse"),
        new LayerEditorOption("PulseWidthModulation", "Pulse Width Modulation")
    };

    public static readonly IReadOnlyList<LayerEditorOption> SimulationReactiveInputs = new[]
    {
        new LayerEditorOption(nameof(SimulationReactiveInput.Level), "Level"),
        new LayerEditorOption(nameof(SimulationReactiveInput.Bass), "Low"),
        new LayerEditorOption(nameof(SimulationReactiveInput.Mid), "Mid"),
        new LayerEditorOption(nameof(SimulationReactiveInput.High), "High"),
        new LayerEditorOption(nameof(SimulationReactiveInput.Frequency), "Frequency"),
        new LayerEditorOption(nameof(SimulationReactiveInput.BassFrequency), "Low Frequency"),
        new LayerEditorOption(nameof(SimulationReactiveInput.MidFrequency), "Mid Frequency"),
        new LayerEditorOption(nameof(SimulationReactiveInput.HighFrequency), "High Frequency")
    };

    public static readonly IReadOnlyList<LayerEditorOption> SimulationReactiveOutputs = new[]
    {
        new LayerEditorOption(nameof(SimulationReactiveOutput.Opacity), "Opacity"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.Framerate), "Framerate"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.HueShift), "Hue Shift"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.HueSpeed), "Hue Speed"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.InjectionNoise), "Injection Dropout"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.ThresholdMin), "Threshold Min"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.ThresholdMax), "Threshold Max"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.PixelSortCellWidth), "Cell Width"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.PixelSortCellHeight), "Cell Height"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.DatamoshFeedback), "Datamosh Feedback"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.DatamoshDisplacement), "Datamosh Displacement"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.FluidFlow), "Fluid Flow"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.TimeSpread), "Time Spread"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.ReactionSeed), "Reaction Seeding"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.KaleidoscopeFeedback), "Kaleidoscope Feedback"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.KaleidoscopeZoom), "Kaleidoscope Zoom"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.KaleidoscopeRotation), "Kaleidoscope Twist"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.ParticleEmission), "Particle Emission"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.ParticleTurbulence), "Particle Turbulence"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.RippleImpulse), "Ripple Impulse"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.RippleRefraction), "Ripple Refraction"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.ChromaticRed), "Red Memory"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.ChromaticGreen), "Green Memory"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.ChromaticBlue), "Blue Memory"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.EdgeThreshold), "Edge Threshold"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.EdgeStrength), "Edge Strength"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.EdgeWidth), "Edge Width"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.EdgeColor), "Edge Color"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.EdgeBackground), "Edge Background"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.ContourFlow), "Contour Flow"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.ContourThickness), "Contour Thickness"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.FluidPersistence), "Fluid Persistence"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.FluidSwirl), "Fluid Swirl"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.TimeScale), "Time Pattern Scale"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.TimeMotion), "Time Pattern Motion"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.ReactionFeed), "Reaction Feed"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.ReactionKill), "Reaction Kill"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.KaleidoscopeFolds), "Kaleidoscope Folds"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.KaleidoscopeCenterX), "Kaleidoscope Center X"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.KaleidoscopeCenterY), "Kaleidoscope Center Y"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.ParticleGravity), "Particle Gravity"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.ParticlePersistence), "Particle Persistence"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.RippleSpeed), "Ripple Wave Speed"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.RippleDamping), "Ripple Persistence"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.ChromaticDrift), "Chromatic Separation"),
        new LayerEditorOption(nameof(SimulationReactiveOutput.ContourPersistence), "Contour Persistence")
    };
}

internal abstract class LayerEditorNotify : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(name);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

internal sealed class LayerEditorAnimation : LayerEditorNotify
{
    private Guid _id;
    private string _type = "ZoomIn";
    private string _loop = "Forward";
    private string _speed = "Normal";
    private string _translateDirection = "Right";
    private string _rotationDirection = "Clockwise";
    private double _startAngleDegrees;
    private double _rotationDegrees = 12.0;
    private double _dvdScale = 0.2;
    private double _beatShakeIntensity = 1.0;
    private double _audioGranularLowGain = 1.0;
    private double _audioGranularMidGain = 1.0;
    private double _audioGranularHighGain = 1.0;
    private double _beatsPerCycle = 1.0;

    public Guid Id
    {
        get => _id;
        set => SetField(ref _id, value);
    }


    public string Type
    {
        get => _type;
        set
        {
            if (SetField(ref _type, value))
            {
                OnPropertyChanged(nameof(IsTranslate));
                OnPropertyChanged(nameof(IsRotate));
                OnPropertyChanged(nameof(IsDvd));
                OnPropertyChanged(nameof(IsBeatShake));
                OnPropertyChanged(nameof(IsAudioGranular));
                OnPropertyChanged(nameof(IsIntensityVisible));
                OnPropertyChanged(nameof(IsAudioGranularEqVisible));
                OnPropertyChanged(nameof(IntensityMax));
                OnPropertyChanged(nameof(IntensityLargeChange));
                OnPropertyChanged(nameof(DisplayName));
                OnPropertyChanged(nameof(CycleMax));
                OnPropertyChanged(nameof(CycleLargeChange));
            }
        }
    }

    public string Loop
    {
        get => _loop;
        set => SetField(ref _loop, value);
    }

    public string Speed
    {
        get => _speed;
        set => SetField(ref _speed, value);
    }

    public string TranslateDirection
    {
        get => _translateDirection;
        set => SetField(ref _translateDirection, value);
    }

    public string RotationDirection
    {
        get => _rotationDirection;
        set => SetField(ref _rotationDirection, value);
    }

    public double RotationDegrees
    {
        get => _rotationDegrees;
        set => SetField(ref _rotationDegrees, value);
    }

    public double StartAngleDegrees
    {
        get => _startAngleDegrees;
        set => SetField(ref _startAngleDegrees, value);
    }

    public double DvdScale
    {
        get => _dvdScale;
        set => SetField(ref _dvdScale, value);
    }

    public double BeatShakeIntensity
    {
        get => _beatShakeIntensity;
        set => SetField(ref _beatShakeIntensity, value);
    }

    public double AudioGranularLowGain
    {
        get => _audioGranularLowGain;
        set => SetField(ref _audioGranularLowGain, value);
    }

    public double AudioGranularMidGain
    {
        get => _audioGranularMidGain;
        set => SetField(ref _audioGranularMidGain, value);
    }

    public double AudioGranularHighGain
    {
        get => _audioGranularHighGain;
        set => SetField(ref _audioGranularHighGain, value);
    }

    public double BeatsPerCycle
    {
        get => _beatsPerCycle;
        set => SetField(ref _beatsPerCycle, value);
    }

    public bool IsTranslate => string.Equals(Type, "Translate", StringComparison.OrdinalIgnoreCase);
    public bool IsRotate => string.Equals(Type, "Rotate", StringComparison.OrdinalIgnoreCase);
    public bool IsDvd => string.Equals(Type, "DvdBounce", StringComparison.OrdinalIgnoreCase);
    public bool IsBeatShake => string.Equals(Type, "BeatShake", StringComparison.OrdinalIgnoreCase);
    public bool IsAudioGranular => string.Equals(Type, "AudioGranular", StringComparison.OrdinalIgnoreCase);

    public bool IsIntensityVisible => IsBeatShake || IsAudioGranular;
    public bool IsAudioGranularEqVisible => IsAudioGranular;
    public double IntensityMax => IsAudioGranular ? 10.0 : 2.0;
    public double IntensityLargeChange => IsAudioGranular ? 1.0 : 0.2;

    public LayerEditorSource? Parent { get; set; }

    public string DisplayName => Type switch
    {
        "ZoomIn" => "Zoom In",
        "DvdBounce" => "DVD Bounce",
        "BeatShake" => "Beat Shake",
        "AudioGranular" => "Audio Granular",
        _ => Type
    };

    public double CycleMax => IsDvd ? 128 : 4096;
    public double CycleLargeChange => IsDvd ? 8 : 32;

    public IReadOnlyList<LayerEditorOption> LoopOptions => LayerEditorOptions.AnimationLoops;
    public IReadOnlyList<LayerEditorOption> SpeedOptions => LayerEditorOptions.AnimationSpeeds;
    public IReadOnlyList<LayerEditorOption> TranslateDirectionOptions => LayerEditorOptions.TranslateDirections;
    public IReadOnlyList<LayerEditorOption> RotationDirectionOptions => LayerEditorOptions.RotationDirections;
}

internal sealed class LayerEditorAutoClipVideoOverride : LayerEditorNotify
{
    private string _filePath = string.Empty;
    private string _blendMode = "Inherit";
    private string _keyMode = "Inherit";
    private string _keyColorHex = "#000000";
    private double _keyTolerance = 0.1;

    public string FilePath
    {
        get => _filePath;
        set
        {
            if (SetField(ref _filePath, value))
            {
                OnPropertyChanged(nameof(DisplayName));
            }
        }
    }

    public string DisplayName => string.IsNullOrWhiteSpace(FilePath) ? "Video" : Path.GetFileName(FilePath);

    public string BlendMode
    {
        get => _blendMode;
        set => SetField(ref _blendMode, value);
    }

    public string KeyMode
    {
        get => _keyMode;
        set
        {
            if (SetField(ref _keyMode, value))
            {
                OnPropertyChanged(nameof(KeyControlsEnabled));
            }
        }
    }

    public string KeyColorHex
    {
        get => _keyColorHex;
        set => SetField(ref _keyColorHex, value);
    }

    public double KeyTolerance
    {
        get => _keyTolerance;
        set => SetField(ref _keyTolerance, value);
    }

    public bool KeyControlsEnabled => !string.Equals(KeyMode, "Disabled", StringComparison.OrdinalIgnoreCase);

    private double _loopBpm;

    /// <summary>Per-file loop BPM tag; 0 inherits the layer/scene BPM.</summary>
    public double LoopBpm
    {
        get => _loopBpm;
        set
        {
            if (SetField(ref _loopBpm, value))
            {
                OnPropertyChanged(nameof(LoopBpmLabel));
            }
        }
    }

    public string LoopBpmLabel => _loopBpm > 0 ? $"{_loopBpm:0.#} BPM" : string.Empty;
    public IReadOnlyList<LayerEditorOption> BlendModeOptions => LayerEditorOptions.AutoClipOverrideBlendModes;
    public IReadOnlyList<LayerEditorOption> KeyModeOptions => LayerEditorOptions.AutoClipKeyModes;
}

internal sealed class LayerEditorSource : LayerEditorNotify
{
    private Guid _id;
    private LayerEditorSourceKind _kind;
    private string _displayName = string.Empty;
    private string? _windowTitle;
    private IntPtr? _windowHandle;
    private string? _webcamId;
    private string? _filePath;
    private string _colorHex = "#000000";
    private string _lastValidColorHex = "#000000";
    private string _blendMode = "Additive";
    private string _fitMode = "Fill";
    private double _opacity = 1.0;
    private double _scale = 1.0;
    private bool _videoAudioEnabled;
    private double _videoAudioVolume = 1.0;
    private bool _videoPlaybackPaused;
    private double _videoPlaybackPosition;
    private double _videoPlaybackPositionSeconds;
    private double _videoPlaybackDurationSeconds;
    private LayerEditorAutoClipVideoOverride? _selectedAutoClipVideoOverride;
    private double _autoClipMinClipSeconds = 2.0;
    private double _autoClipMaxClipSeconds = 5.0;
    private double _autoClipMinDelaySeconds;
    private double _autoClipMaxDelaySeconds;
    private double _autoClipFadeSeconds;
    private bool _autoClipLoopSelectedFile;
    private string _visibilityGroup = string.Empty;
    private bool _autoClipTakeover;
    private bool _autoClipStartWithDelay;
    private bool _autoClipPlayInOrder;
    private bool _autoClipPlayWholeFile;
    private bool _mirror;
    private bool _keyEnabled;
    private string _keyColorHex = "#000000";
    private double _keyTolerance = 0.1;
    private string _pendingTranslateDirection = "Right";
    private string _pendingRotationDirection = "Clockwise";
    private bool _enabled = true;
    private bool _switchChildren;
    private LayerSwitcherChildState _switcherChildState;
    private LayerEditorSimulationLayer? _selectedSimulationLayer;
    private bool _isExpanded = true;
    private bool _isSelected;

    public LayerEditorSource()
    {
        AutoClipVideoPaths.CollectionChanged += (_, _) => OnPropertyChanged(nameof(Details));
        AutoClipVideoOverrides.CollectionChanged += (_, _) => OnPropertyChanged(nameof(Details));
        Children.CollectionChanged += (_, _) => OnPropertyChanged(nameof(CanDriveAspect));
    }

    public Guid Id
    {
        get => _id;
        set => SetField(ref _id, value);
    }

    public LayerEditorSourceKind Kind
    {
        get => _kind;
        set
        {
            if (SetField(ref _kind, value))
            {
                OnPropertyChanged(nameof(IsGroup));
                OnPropertyChanged(nameof(IsSimulationGroup));
                OnPropertyChanged(nameof(IsContainerGroup));
                OnPropertyChanged(nameof(IsWebcam));
                OnPropertyChanged(nameof(IsWindow));
                OnPropertyChanged(nameof(IsFile));
                OnPropertyChanged(nameof(IsColorPlane));
                OnPropertyChanged(nameof(IsProjectM));
                OnPropertyChanged(nameof(IsMilkDrop3));
                OnPropertyChanged(nameof(CanDriveAspect));
                OnPropertyChanged(nameof(SupportsKeying));
                OnPropertyChanged(nameof(IsVideo));
                OnPropertyChanged(nameof(IsAutoClip));
                OnPropertyChanged(nameof(IsMoviePlaylist));
                OnPropertyChanged(nameof(ShowGeneralVideoTransport));
                OnPropertyChanged(nameof(SupportsVideoTransport));
                OnPropertyChanged(nameof(KindLabel));
                OnPropertyChanged(nameof(DisplayLabel));
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public string DisplayName
    {
        get => _displayName;
        set
        {
            if (SetField(ref _displayName, value))
            {
                OnPropertyChanged(nameof(DisplayLabel));
                OnPropertyChanged(nameof(TreeLabel));
            }
        }
    }

    public string? CustomName { get; set; }

    public string? WindowTitle
    {
        get => _windowTitle;
        set
        {
            if (SetField(ref _windowTitle, value))
            {
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public IntPtr? WindowHandle
    {
        get => _windowHandle;
        set => SetField(ref _windowHandle, value);
    }

    public string? WebcamId
    {
        get => _webcamId;
        set
        {
            if (SetField(ref _webcamId, value))
            {
                OnPropertyChanged(nameof(Details));
                OnPropertyChanged(nameof(WebcamChoice));
            }
        }
    }

    // Empty means "Any camera"; bound to the camera picker, whose values are camera IDs.
    public string WebcamChoice => WebcamId ?? string.Empty;

    private string _webcamStatus = string.Empty;
    public string WebcamStatus
    {
        get => _webcamStatus;
        set => SetField(ref _webcamStatus, value);
    }

    private IReadOnlyList<LayerEditorOption> _webcamOptions = Array.Empty<LayerEditorOption>();
    public IReadOnlyList<LayerEditorOption> WebcamOptions
    {
        get => _webcamOptions;
        set
        {
            if (SetField(ref _webcamOptions, value))
            {
                OnPropertyChanged(nameof(WebcamChoice));
            }
        }
    }

    public string? FilePath
    {
        get => _filePath;
        set
        {
            if (SetField(ref _filePath, value))
            {
                OnPropertyChanged(nameof(IsVideo));
                OnPropertyChanged(nameof(DisplayLabel));
                OnPropertyChanged(nameof(SupportsVideoTransport));
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public void ReplaceFile(string path)
    {
        FilePath = path;
        DisplayName = CustomName ?? Path.GetFileName(path);
    }

    public List<string> FilePaths { get; } = new();
    private string? _autoClipCrateFolder;
    public string? AutoClipCrateFolder
    {
        get => _autoClipCrateFolder;
        set
        {
            if (!SetField(ref _autoClipCrateFolder, value)) return;
            OnPropertyChanged(nameof(UsesAutoClipCrate));
            NotifyCrateChanged();
        }
    }

    public bool UsesAutoClipCrate => !string.IsNullOrWhiteSpace(AutoClipCrateFolder);
    public CratePlaylistEdits? AutoClipCrateEdits { get; set; }
    public string? CrateFolder => IsProjectM ? ProjectM.CrateFolder : AutoClipCrateFolder;
    public bool UsesCrate => !string.IsNullOrWhiteSpace(CrateFolder);
    public string CrateLabel => CrateFolder is { } folder ? SyncedCrateLibrary.GetCrateLabel(folder) : string.Empty;

    private IReadOnlyList<CratePlaylistEntry> _cratePlaylist = [];
    public IReadOnlyList<CratePlaylistEntry> CratePlaylist
    {
        get => _cratePlaylist;
        set => SetField(ref _cratePlaylist, value);
    }

    private void NotifyCrateChanged()
    {
        OnPropertyChanged(nameof(CrateFolder));
        OnPropertyChanged(nameof(UsesCrate));
        OnPropertyChanged(nameof(CrateLabel));
        OnPropertyChanged(nameof(Details));
    }

    public ObservableCollection<string> AutoClipVideoPaths { get; } = new();
    public ObservableCollection<LayerEditorAutoClipVideoOverride> AutoClipVideoOverrides { get; } = new();

    public LayerEditorAutoClipVideoOverride? SelectedAutoClipVideoOverride
    {
        get => _selectedAutoClipVideoOverride;
        set => SetField(ref _selectedAutoClipVideoOverride, value);
    }

    public string ColorHex
    {
        get => _colorHex;
        set
        {
            if (SetField(ref _colorHex, value))
            {
                if (MainWindow.TryNormalizeHexColor(value, out string normalized))
                {
                    _lastValidColorHex = normalized;
                }
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public string LastValidColorHex => _lastValidColorHex;

    public double AutoClipMinClipSeconds
    {
        get => _autoClipMinClipSeconds;
        set => SetField(ref _autoClipMinClipSeconds, value);
    }

    public double AutoClipMaxClipSeconds
    {
        get => _autoClipMaxClipSeconds;
        set => SetField(ref _autoClipMaxClipSeconds, value);
    }

    public double AutoClipMinDelaySeconds
    {
        get => _autoClipMinDelaySeconds;
        set => SetField(ref _autoClipMinDelaySeconds, value);
    }

    public double AutoClipMaxDelaySeconds
    {
        get => _autoClipMaxDelaySeconds;
        set => SetField(ref _autoClipMaxDelaySeconds, value);
    }

    public double AutoClipFadeSeconds
    {
        get => _autoClipFadeSeconds;
        set => SetField(ref _autoClipFadeSeconds, value);
    }

    public string VisibilityGroup
    {
        get => _visibilityGroup;
        set => SetField(ref _visibilityGroup, value);
    }

    public bool AutoClipTakeover
    {
        get => _autoClipTakeover;
        set => SetField(ref _autoClipTakeover, value);
    }

    public bool AutoClipStartWithDelay
    {
        get => _autoClipStartWithDelay;
        set => SetField(ref _autoClipStartWithDelay, value);
    }

    public bool AutoClipPlayInOrder
    {
        get => _autoClipPlayInOrder;
        set => SetField(ref _autoClipPlayInOrder, value);
    }

    public bool AutoClipPlayWholeFile
    {
        get => _autoClipPlayWholeFile;
        set => SetField(ref _autoClipPlayWholeFile, value);
    }

    public bool SupportsVisibilityGroup => !IsSimulationGroup;

    public bool AutoClipLoopSelectedFile
    {
        get => _autoClipLoopSelectedFile;
        set => SetField(ref _autoClipLoopSelectedFile, value);
    }

    private bool _supportsTempoSync;
    private bool _tempoSyncEnabled;
    private double _tempoLoopBpm;
    private double _sceneLoopBpm = TempoSyncSettings.DefaultLoopBpm;

    /// <summary>File video/GIF and AutoClip layers can lock their loops to the beat clock.</summary>
    public bool SupportsTempoSync
    {
        get => _supportsTempoSync;
        set => SetField(ref _supportsTempoSync, value);
    }

    public bool TempoSyncEnabled
    {
        get => _tempoSyncEnabled;
        set => SetField(ref _tempoSyncEnabled, value);
    }

    /// <summary>Layer loop BPM; 0 inherits the scene's Video Loop BPM.</summary>
    public double TempoLoopBpm
    {
        get => _tempoLoopBpm;
        set
        {
            if (SetField(ref _tempoLoopBpm, value))
            {
                OnPropertyChanged(nameof(TempoLoopBpmText));
            }
        }
    }

    public double SceneLoopBpm
    {
        get => _sceneLoopBpm;
        set
        {
            if (SetField(ref _sceneLoopBpm, value))
            {
                OnPropertyChanged(nameof(TempoLoopBpmHint));
            }
        }
    }

    /// <summary>Text-box view of <see cref="TempoLoopBpm"/>: blank means "scene default".</summary>
    public string TempoLoopBpmText
    {
        get => _tempoLoopBpm > 0 ? _tempoLoopBpm.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : string.Empty;
        set => TempoLoopBpm = double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double bpm) && bpm > 0
            ? TempoSyncSettings.NormalizeBpm(bpm)
            : 0;
    }

    public string TempoLoopBpmHint => $"blank = scene default ({_sceneLoopBpm:0.#} BPM)";

    public string BlendMode
    {
        get => _blendMode;
        set
        {
            if (SetField(ref _blendMode, value))
            {
                OnPropertyChanged(nameof(IsNormalBlend));
                OnPropertyChanged(nameof(SupportsKeying));
            }
        }
    }

    private LayerGroupCanvas _groupCanvas;
    public LayerGroupCanvas GroupCanvas
    {
        get => _groupCanvas;
        set
        {
            if (SetField(ref _groupCanvas, value))
            {
                OnPropertyChanged(nameof(GroupCanvasLabel));
                OnPropertyChanged(nameof(CanDriveAspect));
            }
        }
    }

    public string GroupCanvasLabel => GroupCanvas.IsAuto ? "Auto…" : $"{GroupCanvas}…";

    public string FitMode
    {
        get => _fitMode;
        set => SetField(ref _fitMode, value);
    }

    public double Opacity
    {
        get => _opacity;
        set => SetField(ref _opacity, value);
    }

    public double Scale
    {
        get => _scale;
        set
        {
            if (SetField(ref _scale, LayerEditorOptions.NormalizeLayerScale(value)))
            {
                OnPropertyChanged(nameof(ScaleSliderPosition));
            }
        }
    }

    public double ScaleSliderPosition
    {
        get => LayerEditorOptions.LayerScaleToSliderPosition(Scale);
        set => Scale = LayerEditorOptions.SliderPositionToLayerScale(value);
    }

    public bool VideoAudioEnabled
    {
        get => _videoAudioEnabled;
        set => SetField(ref _videoAudioEnabled, value);
    }

    public double VideoAudioVolume
    {
        get => _videoAudioVolume;
        set => SetField(ref _videoAudioVolume, value);
    }

    public bool VideoPlaybackPaused
    {
        get => _videoPlaybackPaused;
        set
        {
            if (SetField(ref _videoPlaybackPaused, value))
            {
                OnPropertyChanged(nameof(VideoPlaybackToggleLabel));
            }
        }
    }

    public double VideoPlaybackPosition
    {
        get => _videoPlaybackPosition;
        set => SetField(ref _videoPlaybackPosition, value);
    }

    public double VideoPlaybackPositionSeconds
    {
        get => _videoPlaybackPositionSeconds;
        set
        {
            if (SetField(ref _videoPlaybackPositionSeconds, value))
            {
                OnPropertyChanged(nameof(VideoPlaybackTimeLabel));
            }
        }
    }

    public double VideoPlaybackDurationSeconds
    {
        get => _videoPlaybackDurationSeconds;
        set
        {
            if (SetField(ref _videoPlaybackDurationSeconds, value))
            {
                OnPropertyChanged(nameof(VideoPlaybackTimeLabel));
                OnPropertyChanged(nameof(VideoSeekAvailable));
                OnPropertyChanged(nameof(MovieScrubTimeLabel));
            }
        }
    }

    public bool Mirror
    {
        get => _mirror;
        set => SetField(ref _mirror, value);
    }

    public bool KeyEnabled
    {
        get => _keyEnabled;
        set => SetField(ref _keyEnabled, value);
    }

    public string KeyColorHex
    {
        get => _keyColorHex;
        set => SetField(ref _keyColorHex, value);
    }

    public double KeyTolerance
    {
        get => _keyTolerance;
        set => SetField(ref _keyTolerance, value);
    }

    public string PendingTranslateDirection
    {
        get => _pendingTranslateDirection;
        set => SetField(ref _pendingTranslateDirection, value);
    }

    public string PendingRotationDirection
    {
        get => _pendingRotationDirection;
        set => SetField(ref _pendingRotationDirection, value);
    }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (SetField(ref _enabled, value))
            {
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public bool IndependentFilePlayback { get; set; }

    public LayerSwitcherChildState SwitcherChildState
    {
        get => _switcherChildState;
        set
        {
            if (!SetField(ref _switcherChildState, value)) return;
            OnPropertyChanged(nameof(IsSwitcherChild));
            OnPropertyChanged(nameof(IsLiveSwitchChild));
            OnPropertyChanged(nameof(CanGoLive));
        }
    }

    public bool IsSwitcherChild => SwitcherChildState != LayerSwitcherChildState.None;
    public bool IsLiveSwitchChild => SwitcherChildState == LayerSwitcherChildState.Live;
    public bool CanGoLive => SwitcherChildState == LayerSwitcherChildState.Available;

    public bool SwitchChildren
    {
        get => _switchChildren;
        set
        {
            if (!SetField(ref _switchChildren, value)) return;
            OnPropertyChanged(nameof(KindLabel));
            OnPropertyChanged(nameof(DisplayLabel));
            OnPropertyChanged(nameof(TreeLabel));
        }
    }

    public LayerEditorSource? Parent { get; set; }

    public ObservableCollection<LayerEditorSource> Children { get; } = new();
    public ObservableCollection<LayerEditorSimulationLayer> SimulationLayers { get; } = new();

    public ObservableCollection<LayerEditorAnimation> Animations { get; } = new();

    public LayerEditorSimulationLayer? SelectedSimulationLayer
    {
        get => _selectedSimulationLayer;
        set => SetField(ref _selectedSimulationLayer, value);
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetField(ref _isExpanded, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    public bool IsGroup => Kind == LayerEditorSourceKind.Group;
    public bool IsSimulationGroup => Kind == LayerEditorSourceKind.SimGroup;
    public bool IsContainerGroup => IsGroup || IsSimulationGroup;
    public bool IsWebcam => Kind == LayerEditorSourceKind.Webcam;
    public bool IsWindow => Kind == LayerEditorSourceKind.Window;
    public bool IsFile => Kind == LayerEditorSourceKind.File;
    private ProjectMSettings _projectM = new();
    public ProjectMSettings ProjectM
    {
        get => _projectM;
        set { if (SetField(ref _projectM, value)) NotifyCrateChanged(); }
    }
    public bool IsProjectM => Kind == LayerEditorSourceKind.ProjectM;
    public bool IsMilkDrop3 => Kind == LayerEditorSourceKind.MilkDrop3;
    public bool IsColorPlane => Kind == LayerEditorSourceKind.ColorPlane;
    public bool CanDriveAspect => !IsColorPlane && !IsProjectM &&
                                  (!IsGroup || !GroupCanvas.IsAuto || Children.Count == 0 || Children.Any(child => child.CanDriveAspect));
    public MoviePlaylistSettings MoviePlaylist { get; set; } = new();
    private MoviePlaylistEntry? _selectedMovie;
    public MoviePlaylistEntry? SelectedMovie { get => _selectedMovie; set => SetField(ref _selectedMovie, value); }
    private MoviePlaylistEntry? _playingMovie;
    public MoviePlaylistEntry? PlayingMovie { get => _playingMovie; set => SetField(ref _playingMovie, value); }
    private double _movieScrubSeconds;
    public double MovieScrubSeconds
    {
        get => _movieScrubSeconds;
        set { if (SetField(ref _movieScrubSeconds, value)) OnPropertyChanged(nameof(MovieScrubTimeLabel)); }
    }
    public string MovieScrubTimeLabel => $"{FormatPlaybackTime(MovieScrubSeconds)} / {FormatPlaybackTime(VideoPlaybackDurationSeconds)}";
    public bool HasMovies => MoviePlaylist.Movies.Count > 0;
    private string _movieJumpTime = "00:00:00";
    public string MovieJumpTime { get => _movieJumpTime; set => SetField(ref _movieJumpTime, value); }
    private string _currentMovieLabel = "Preparing playlist";
    public string CurrentMovieLabel { get => _currentMovieLabel; set => SetField(ref _currentMovieLabel, value); }
    public bool IsMoviePlaylist => Kind == LayerEditorSourceKind.MoviePlaylist;
    public bool ShowGeneralVideoTransport => !IsMoviePlaylist;
    public void NotifyMoviePlaylistChanged()
    {
        OnPropertyChanged(nameof(Details));
        OnPropertyChanged(nameof(HasMovies));
    }
    public bool IsAutoClip => Kind == LayerEditorSourceKind.AutoClip;
    public bool IsNormalBlend => string.Equals(BlendMode, "Normal", StringComparison.OrdinalIgnoreCase);
    public bool SupportsKeying => IsNormalBlend && !IsColorPlane;
    public bool IsVideo =>
        Kind == LayerEditorSourceKind.VideoSequence ||
        Kind == LayerEditorSourceKind.MoviePlaylist ||
        Kind == LayerEditorSourceKind.AutoClip ||
        Kind == LayerEditorSourceKind.Youtube ||
        (Kind == LayerEditorSourceKind.File && !string.IsNullOrWhiteSpace(FilePath) &&
            (FileCaptureService.IsVideoPath(FilePath) || FilePath.StartsWith("youtube:")));
    public bool VideoSeekAvailable => VideoPlaybackDurationSeconds > 0.001;
    public bool SupportsVideoTransport => IsVideo && !IsAutoClip;
    public string VideoPlaybackToggleLabel => VideoPlaybackPaused ? "Play" : "Pause";
    public string VideoPlaybackTimeLabel => $"{FormatPlaybackTime(VideoPlaybackPositionSeconds)} / {FormatPlaybackTime(VideoPlaybackDurationSeconds)}";

    public string KindLabel => Kind switch
    {
        LayerEditorSourceKind.Webcam => "Camera",
        LayerEditorSourceKind.File => "File",
        LayerEditorSourceKind.ColorPlane => "Color Plane",
        LayerEditorSourceKind.ProjectM => "MilkDrop / projectM",
        LayerEditorSourceKind.MilkDrop3 => "MilkDrop 3 Live",
        LayerEditorSourceKind.Youtube => "YouTube",
        LayerEditorSourceKind.MoviePlaylist => "Movie Playlist",
        LayerEditorSourceKind.VideoSequence => "Video Sequence",
        LayerEditorSourceKind.AutoClip => "AutoClip",
        LayerEditorSourceKind.Group => SwitchChildren ? "Layer Switcher" : "Group",
        LayerEditorSourceKind.SimGroup => "Sim Group",
        LayerEditorSourceKind.Window => "Window",
        _ => "Source"
    };

    public string DisplayLabel => string.IsNullOrWhiteSpace(DisplayName) ? KindLabel : $"{KindLabel}: {DisplayName}";

    public string TreeLabel => string.IsNullOrWhiteSpace(DisplayName) ? KindLabel : DisplayName;

    public string Details => Kind switch
    {
        LayerEditorSourceKind.Window => string.IsNullOrWhiteSpace(WindowTitle) ? "Window source" : WindowTitle,
        LayerEditorSourceKind.Webcam => string.IsNullOrWhiteSpace(WebcamId) ? "Any available camera" : "Camera layer",
        LayerEditorSourceKind.File => string.IsNullOrWhiteSpace(FilePath) ? "File source" : FilePath,
        LayerEditorSourceKind.MilkDrop3 => "Live output from the MilkDrop 3 app",
        LayerEditorSourceKind.ProjectM when UsesCrate => $"{ProjectM.Order} | {ProjectM.Advance}",
        LayerEditorSourceKind.ProjectM => $"{ProjectM.Presets.Count} presets | {ProjectM.Order} | {ProjectM.Advance}",
        LayerEditorSourceKind.ColorPlane => string.IsNullOrWhiteSpace(ColorHex) ? "Solid color" : ColorHex,
        LayerEditorSourceKind.Youtube => string.IsNullOrWhiteSpace(FilePath) ? "YouTube source" : FilePath,
        LayerEditorSourceKind.MoviePlaylist => $"{MoviePlaylist.Movies.Count} movies · loops in order",
        LayerEditorSourceKind.VideoSequence => FilePaths.Count > 0 ? $"{FilePaths.Count} files" : "Video sequence",
        LayerEditorSourceKind.AutoClip when UsesAutoClipCrate => $"Synced crate · {CrateLabel}",
        LayerEditorSourceKind.AutoClip => $"{AutoClipVideoPaths.Count} video{(AutoClipVideoPaths.Count == 1 ? string.Empty : "s")}",
        LayerEditorSourceKind.Group => "Layer group",
        LayerEditorSourceKind.SimGroup => $"{(Enabled ? "Enabled" : "Disabled")} | {SimulationLayers.Count} sim layer{(SimulationLayers.Count == 1 ? string.Empty : "s")}",
        _ => string.Empty
    };

    public IReadOnlyList<LayerEditorOption> BlendModeOptions => LayerEditorOptions.BlendModes;
    public IReadOnlyList<LayerEditorOption> FitModeOptions => LayerEditorOptions.FitModes;
    public IReadOnlyList<LayerEditorOption> AnimationTypeOptions => LayerEditorOptions.AnimationTypes;
    public IReadOnlyList<LayerEditorOption> TranslateDirectionOptions => LayerEditorOptions.TranslateDirections;
    public IReadOnlyList<LayerEditorOption> RotationDirectionOptions => LayerEditorOptions.RotationDirections;

    private static string FormatPlaybackTime(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
        {
            return "0:00";
        }

        var duration = TimeSpan.FromSeconds(seconds);
        if (duration.TotalHours >= 1)
        {
            return duration.ToString(@"h\:mm\:ss");
        }

        return duration.ToString(@"m\:ss");
    }
}

internal sealed class LayerEditorViewModel : LayerEditorNotify
{
    private bool _liveMode = true;
    private bool _sourceAudioMasterEnabled = true;
    private double _sourceAudioMasterVolume = 1.0;
    private int _simulationHeight = 144;
    private int _simulationDepth = 24;
    private double _simulationFramerate = 60.0;
    private double _globalSimulationLifeOpacity = 1.0;
    private ObservableCollection<LayerEditorSimulationLayer> _simulationLayers = new();
    private LayerEditorSimulationLayer? _selectedSimulationLayer;
    private ObservableCollection<LayerEditorSource> _sources = new();
    private LayerEditorSource? _selectedSource;

    public bool LiveMode
    {
        get => _liveMode;
        set => SetField(ref _liveMode, value);
    }

    public bool SourceAudioMasterEnabled
    {
        get => _sourceAudioMasterEnabled;
        set => SetField(ref _sourceAudioMasterEnabled, value);
    }

    public double SourceAudioMasterVolume
    {
        get => _sourceAudioMasterVolume;
        set => SetField(ref _sourceAudioMasterVolume, value);
    }

    public int SimulationHeight
    {
        get => _simulationHeight;
        set => SetField(ref _simulationHeight, value);
    }

    public int SimulationDepth
    {
        get => _simulationDepth;
        set => SetField(ref _simulationDepth, value);
    }

    public double SimulationFramerate
    {
        get => _simulationFramerate;
        set => SetField(ref _simulationFramerate, value);
    }

    public double GlobalSimulationLifeOpacity
    {
        get => _globalSimulationLifeOpacity;
        set => SetField(ref _globalSimulationLifeOpacity, value);
    }

    public ObservableCollection<LayerEditorSimulationLayer> SimulationLayers
    {
        get => _simulationLayers;
        set => SetField(ref _simulationLayers, value);
    }

    public LayerEditorSimulationLayer? SelectedSimulationLayer
    {
        get => _selectedSimulationLayer;
        set => SetField(ref _selectedSimulationLayer, value);
    }

    public ObservableCollection<LayerEditorSource> Sources
    {
        get => _sources;
        set => SetField(ref _sources, value);
    }

    public LayerEditorSource? SelectedSource
    {
        get => _selectedSource;
        set => SetField(ref _selectedSource, value);
    }

    private int? _fixedSceneHeight;
    public int? FixedSceneHeight
    {
        get => _fixedSceneHeight;
        set
        {
            if (SetField(ref _fixedSceneHeight, value))
            {
                OnPropertyChanged(nameof(CanChangeSimulationHeight));
            }
        }
    }

    public bool CanChangeSimulationHeight => !_fixedSceneHeight.HasValue;
    private IReadOnlyList<int> _simulationHeightOptions = LayerEditorOptions.SimulationHeightPresets;
    public IReadOnlyList<int> SimulationHeightOptions
    {
        get => _simulationHeightOptions;
        private set => SetField(ref _simulationHeightOptions, value);
    }

    public void SetSimulationHeightOptions(int height, bool fixedResolution)
    {
        FixedSceneHeight = fixedResolution ? height : null;
        var presets = LayerEditorOptions.SimulationHeightPresets;
        SimulationHeightOptions = fixedResolution ? [height]
            : presets.Contains(height) ? presets : presets.Append(height).Order().ToArray();
    }
    public IReadOnlyList<LayerEditorOption> BlendModeOptions => LayerEditorOptions.BlendModes;
}

internal sealed class LayerEditorProjectSettings
{
    public int Height { get; set; } = 144;
    public LayerGroupCanvas? SceneCanvas { get; set; }
    public int Depth { get; set; } = 24;
    public double Framerate { get; set; } = 60;
    public double LifeOpacity { get; set; } = 1.0;
    public double RgbHueShiftDegrees { get; set; }
    public double RgbHueShiftSpeedDegreesPerSecond { get; set; }
    public bool InvertComposite { get; set; }
    public bool Passthrough { get; set; }
    public string CompositeBlendMode { get; set; } = "Additive";
}

internal sealed class LayerEditorSimulationReactiveMapping : LayerEditorNotify
{
    private Guid _id;
    private string _input = nameof(SimulationReactiveInput.Level);
    private string _output = nameof(SimulationReactiveOutput.Opacity);
    private double _amount = 1.0;
    private double _thresholdMin;
    private double _thresholdMax = 1.0;
    private double _attackMs = 5, _releaseMs = 80;
    public double AttackMs { get => _attackMs; set => SetField(ref _attackMs, SimulationReactivity.ClampAttack(value)); }
    public double ReleaseMs { get => _releaseMs; set => SetField(ref _releaseMs, SimulationReactivity.ClampRelease(value)); }
    public double AmountMinimum => -AmountMaximum;
    private string _liveStatus = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public string LiveStatus { get => _liveStatus; set => SetField(ref _liveStatus, value); }
    public string MappingHint => ParseOutput(Output) switch
    {
        SimulationReactiveOutput.Opacity => "Positive: louder = stronger effect. Negative: louder = weaker effect. Subtractive blend darkens as opacity rises. Base opacity is the ceiling; lower layers remain visible.",
        SimulationReactiveOutput.InjectionNoise => "Injection Dropout: higher values discard more incoming cells; 100% blocks new injection. Existing Life keeps evolving.",
        SimulationReactiveOutput.ThresholdMax => "Positive strength lowers the upper cutoff; negative raises it. The cutoff stops at Threshold Min.",
        SimulationReactiveOutput.ThresholdMin => "Positive strength raises the lower cutoff; negative lowers it. The cutoff stops at Threshold Max.",
        _ => ""
    };

    public Guid Id
    {
        get => _id;
        set => SetField(ref _id, value);
    }

    public string Input
    {
        get => _input;
        set
        {
            if (SetField(ref _input, value))
            {
                OnPropertyChanged(nameof(DisplayText));
            }
        }
    }

    public string Output
    {
        get => _output;
        set
        {
            // WPF briefly clears SelectedValue when ItemsSource changes; that is not
            // an authored edit. Keep old unsupported mappings until explicitly replaced.
            if (string.IsNullOrWhiteSpace(value)) return;
            if (SetField(ref _output, value))
            {
                RefreshOutputOptions();
                Amount = SimulationReactivity.ClampAmount(ParseOutput(value), Amount);
                OnPropertyChanged(nameof(IsHueShiftOutput));
                OnPropertyChanged(nameof(AmountMaximum));
                OnPropertyChanged(nameof(AmountMinimum));
                OnPropertyChanged(nameof(MappingHint));
                OnPropertyChanged(nameof(AmountTickFrequency));
                OnPropertyChanged(nameof(AmountLargeChange));
                OnPropertyChanged(nameof(AmountSmallChange));
                OnPropertyChanged(nameof(AmountLabel));
                OnPropertyChanged(nameof(AmountDisplay));
                OnPropertyChanged(nameof(DisplayText));
            }
        }
    }

    public double Amount
    {
        get => _amount;
        set
        {
            double clamped = SimulationReactivity.ClampAmount(ParseOutput(Output), value);
            if (SetField(ref _amount, clamped))
            {
                OnPropertyChanged(nameof(AmountDisplay));
                OnPropertyChanged(nameof(DisplayText));
            }
        }
    }

    public double ThresholdMin
    {
        get => _thresholdMin;
        set
        {
            double clamped = Math.Clamp(value, 0, 1);
            if (SetField(ref _thresholdMin, clamped))
            {
                if (_thresholdMax < clamped)
                {
                    _thresholdMax = clamped;
                    OnPropertyChanged(nameof(ThresholdMax));
                    OnPropertyChanged(nameof(ThresholdMaxDisplay));
                }

                OnPropertyChanged(nameof(ThresholdMinDisplay));
                OnPropertyChanged(nameof(DisplayText));
            }
        }
    }

    public double ThresholdMax
    {
        get => _thresholdMax;
        set
        {
            double clamped = Math.Clamp(value, 0, 1);
            if (SetField(ref _thresholdMax, clamped))
            {
                if (_thresholdMin > clamped)
                {
                    _thresholdMin = clamped;
                    OnPropertyChanged(nameof(ThresholdMin));
                    OnPropertyChanged(nameof(ThresholdMinDisplay));
                }

                OnPropertyChanged(nameof(ThresholdMaxDisplay));
                OnPropertyChanged(nameof(DisplayText));
            }
        }
    }

    public bool IsHueShiftOutput => ParseOutput(Output) == SimulationReactiveOutput.HueShift;
    public bool IsHueSpeedOutput => ParseOutput(Output) == SimulationReactiveOutput.HueSpeed;
    public double AmountMaximum => SimulationReactivity.MaximumAmount(ParseOutput(Output));
    public double AmountTickFrequency => ParseOutput(Output) switch
    {
        SimulationReactiveOutput.TimeScale => 0.115000,
        SimulationReactiveOutput.ReactionFeed => 0.000700,
        SimulationReactiveOutput.ReactionKill => 0.000450,
        SimulationReactiveOutput.KaleidoscopeFolds => 0.140000,
        SimulationReactiveOutput.ParticleGravity => 0.020000,
        SimulationReactiveOutput.RippleDamping => 0.000990,

        SimulationReactiveOutput.KaleidoscopeZoom => 0.005,
        SimulationReactiveOutput.KaleidoscopeRotation => 0.5,
        SimulationReactiveOutput.HueShift => 15.0,
        SimulationReactiveOutput.HueSpeed => 10.0,
        SimulationReactiveOutput.PixelSortCellWidth => 1.0,
        SimulationReactiveOutput.PixelSortCellHeight => 1.0,
        _ => 0.05
    };
    public double AmountLargeChange => ParseOutput(Output) switch
    {
        SimulationReactiveOutput.TimeScale => 1.150000,
        SimulationReactiveOutput.ReactionFeed => 0.007000,
        SimulationReactiveOutput.ReactionKill => 0.004500,
        SimulationReactiveOutput.KaleidoscopeFolds => 1.400000,
        SimulationReactiveOutput.ParticleGravity => 0.200000,
        SimulationReactiveOutput.RippleDamping => 0.009900,

        SimulationReactiveOutput.KaleidoscopeZoom => 0.01,
        SimulationReactiveOutput.KaleidoscopeRotation => 1.0,
        SimulationReactiveOutput.HueShift => 15.0,
        SimulationReactiveOutput.HueSpeed => 10.0,
        SimulationReactiveOutput.PixelSortCellWidth => 5.0,
        SimulationReactiveOutput.PixelSortCellHeight => 5.0,
        _ => 0.1
    };
    public double AmountSmallChange => ParseOutput(Output) switch
    {
        SimulationReactiveOutput.TimeScale => 0.115000,
        SimulationReactiveOutput.ReactionFeed => 0.000700,
        SimulationReactiveOutput.ReactionKill => 0.000450,
        SimulationReactiveOutput.KaleidoscopeFolds => 0.140000,
        SimulationReactiveOutput.ParticleGravity => 0.020000,
        SimulationReactiveOutput.RippleDamping => 0.000990,

        SimulationReactiveOutput.KaleidoscopeZoom => 0.001,
        SimulationReactiveOutput.KaleidoscopeRotation => 0.1,
        SimulationReactiveOutput.HueShift => 1.0,
        SimulationReactiveOutput.HueSpeed => 1.0,
        SimulationReactiveOutput.PixelSortCellWidth => 1.0,
        SimulationReactiveOutput.PixelSortCellHeight => 1.0,
        _ => 0.05
    };
    public string AmountLabel => ParseOutput(Output) switch
    {
        SimulationReactiveOutput.KaleidoscopeZoom => "Max ±Zoom",
        SimulationReactiveOutput.KaleidoscopeRotation => "Max ±Deg/step",
        SimulationReactiveOutput.HueShift => "Degrees",
        SimulationReactiveOutput.HueSpeed => "Deg/sec",
        SimulationReactiveOutput.PixelSortCellWidth => "Max ±Pixels",
        SimulationReactiveOutput.PixelSortCellHeight => "Max ±Pixels",
        _ => "Strength"
    };
    public string AmountDisplay => ParseOutput(Output) switch
    {
        SimulationReactiveOutput.TimeScale => $"{Amount:+0.000;-0.000;0}",
        SimulationReactiveOutput.ReactionFeed => $"{Amount:+0.000;-0.000;0}",
        SimulationReactiveOutput.ReactionKill => $"{Amount:+0.000;-0.000;0}",
        SimulationReactiveOutput.KaleidoscopeFolds => $"{Amount:+0.000;-0.000;0}",
        SimulationReactiveOutput.ParticleGravity => $"{Amount:+0.000;-0.000;0}",
        SimulationReactiveOutput.RippleDamping => $"{Amount:+0.000;-0.000;0}",

        SimulationReactiveOutput.KaleidoscopeZoom => $"{Amount:0.000}×",
        SimulationReactiveOutput.KaleidoscopeRotation => $"{Amount:0.#}°/step",
        SimulationReactiveOutput.HueShift => $"{Amount:0.#}deg",
        SimulationReactiveOutput.HueSpeed => $"{Amount:0.#}deg/s",
        SimulationReactiveOutput.PixelSortCellWidth => $"{Amount:0.#}px",
        SimulationReactiveOutput.PixelSortCellHeight => $"{Amount:0.#}px",
        _ => $"{Amount:P0}"
    };
    public string ThresholdMinDisplay => $"{ThresholdMin:P0}";
    public string ThresholdMaxDisplay => $"{ThresholdMax:P0}";
    public string DisplayText => $"{ResolveLabel(Input, LayerEditorOptions.SimulationReactiveInputs)} -> {ResolveLabel(Output, LayerEditorOptions.SimulationReactiveOutputs)} ({AmountDisplay}, In {ThresholdMinDisplay}-{ThresholdMaxDisplay})";

    public IReadOnlyList<LayerEditorOption> InputOptions => LayerEditorOptions.SimulationReactiveInputs;
    private LayerEditorSimulationLayerType _simulationType = LayerEditorSimulationLayerType.Life;
    private string? _simulationLifeMode;
    private IReadOnlyList<LayerEditorOption>? _outputOptions;
    public IReadOnlyList<LayerEditorOption> OutputOptions => _outputOptions ??= BuildOutputOptions();
    internal void SetSimulationType(LayerEditorSimulationLayerType type, string? lifeMode = null)
    {
        if (_simulationType == type && _simulationLifeMode == lifeMode && _outputOptions != null) return;
        _simulationType = type;
        _simulationLifeMode = lifeMode;
        RefreshOutputOptions();
    }
    private IReadOnlyList<LayerEditorOption> BuildOutputOptions()
    {
        var supported = LayerEditorOptions.SimulationReactiveOutputs
            .Where(o => SimulationMappingOptions.Supports(_simulationType, o.Value, _simulationLifeMode)).ToList();
        if (!supported.Any(o => o.Value == Output))
            supported.Add(new(Output, ResolveLabel(Output, LayerEditorOptions.SimulationReactiveOutputs) + " (not used by this sim)", false));
        return supported;
    }
    private void RefreshOutputOptions()
    {
        var updated = BuildOutputOptions();
        if (_outputOptions != null && _outputOptions.Select(o => (o.Value, o.IsEnabled, o.Label)).SequenceEqual(updated.Select(o => (o.Value, o.IsEnabled, o.Label)))) return;
        _outputOptions = updated;
        OnPropertyChanged(nameof(OutputOptions));
        OnPropertyChanged(nameof(Output));
    }

    private static SimulationReactiveOutput ParseOutput(string? value)
    {
        return Enum.TryParse<SimulationReactiveOutput>(value, true, out var output)
            ? output
            : SimulationReactiveOutput.Opacity;
    }

    private static string ResolveLabel(string? value, IReadOnlyList<LayerEditorOption> options)
    {
        foreach (var option in options)
        {
            if (string.Equals(option.Value, value, StringComparison.OrdinalIgnoreCase))
            {
                return option.Label;
            }
        }

        return value ?? string.Empty;
    }
}

internal sealed class LayerEditorSimulationLayer : LayerEditorNotify
{
    public LayerEditorSimulationLayer() => _reactiveMappings.CollectionChanged += ReactiveMappingsChanged;
    private void ReactiveMappingsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => RefreshMappingOptions();
    private void RefreshMappingOptions()
    {
        foreach (var mapping in _reactiveMappings) mapping.SetSimulationType(LayerType, LifeMode);
    }
    private Guid _id;
    private LayerEditorSimulationItemKind _kind = LayerEditorSimulationItemKind.Layer;
    private LayerEditorSimulationLayerType _layerType = LayerEditorSimulationLayerType.Life;
    private string _name = "Life Sim";
    private bool _enabled = true;
    private string _inputFunction = "Direct";
    private string _blendMode = "Subtractive";
    private string _injectionMode = "Threshold";
    private string _lifeMode = "NaiveGrayscale";
    private string _binningMode = "Fill";
    private double _injectionNoise;
    private double _lifeOpacity = 1.0;
    private double _thresholdMin = 0.35;
    private double _thresholdMax = 0.75;
    private bool _invertThreshold;
    private double _rgbHueShiftDegrees;
    private double _rgbHueShiftSpeedDegreesPerSecond;
    private double _audioFrequencyHueShiftDegrees;
    private int _pixelSortCellWidth = 12;
    private int _pixelSortCellHeight = 8;
    private ObservableCollection<LayerEditorSimulationReactiveMapping> _reactiveMappings = new();
    private ObservableCollection<LayerEditorSimulationLayer> _children = new();
    private bool _isExpanded = true;
    private bool _isSelected;
    private LayerEditorSimulationLayer? _parent;

    public Guid Id
    {
        get => _id;
        set => SetField(ref _id, value);
    }

    public LayerEditorSimulationItemKind Kind
    {
        get => _kind;
        set
        {
            if (SetField(ref _kind, value))
            {
                OnPropertyChanged(nameof(IsGroup));
                OnPropertyChanged(nameof(KindLabel));
                OnPropertyChanged(nameof(TreeLabel));
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public string Name
    {
        get => _name;
        set
        {
            if (SetField(ref _name, value))
            {
                OnPropertyChanged(nameof(TreeLabel));
                Parent?.NotifyDetailsChanged();
            }
        }
    }

    public LayerEditorSimulationLayerType LayerType
    {
        get => _layerType;
        set
        {
            if (SetField(ref _layerType, value))
            {
                OnPropertyChanged(nameof(TypeLabel));
                OnPropertyChanged(nameof(IsLifeLayer));
                OnPropertyChanged(nameof(SupportsHue));
                OnPropertyChanged(nameof(IsPixelSortLayer));
                OnPropertyChanged(nameof(IsDatamoshLayer));
                OnPropertyChanged(nameof(IsFluidInkLayer));
                OnPropertyChanged(nameof(IsTimeDisplacementLayer));
                OnPropertyChanged(nameof(IsReactionDiffusionLayer));
                OnPropertyChanged(nameof(IsFeedbackKaleidoscopeLayer));
                OnPropertyChanged(nameof(IsParticleErosionLayer));
                OnPropertyChanged(nameof(IsRippleFieldLayer));
                OnPropertyChanged(nameof(IsChromaticMemoryLayer));
                OnPropertyChanged(nameof(IsEdgeDetectLayer));
                OnPropertyChanged(nameof(IsContourCurrentLayer));

                RefreshMappingOptions();
                OnPropertyChanged(nameof(KindLabel));
                OnPropertyChanged(nameof(TreeLabel));
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (SetField(ref _enabled, value))
            {
                OnPropertyChanged(nameof(Details));
                Parent?.NotifyDetailsChanged();
            }
        }
    }

    public string InputFunction
    {
        get => _inputFunction;
        set
        {
            if (SetField(ref _inputFunction, value))
            {
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public string BlendMode
    {
        get => _blendMode;
        set
        {
            if (SetField(ref _blendMode, value))
            {
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public string InjectionMode
    {
        get => _injectionMode;
        set
        {
            if (SetField(ref _injectionMode, value))
            {
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public string LifeMode
    {
        get => _lifeMode;
        set
        {
            if (SetField(ref _lifeMode, value))
            {
                OnPropertyChanged(nameof(SupportsLifeThresholds));
                OnPropertyChanged(nameof(SupportsHue));
                OnPropertyChanged(nameof(LifeControlHint));
                RefreshMappingOptions();
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public string BinningMode
    {
        get => _binningMode;
        set
        {
            if (SetField(ref _binningMode, value))
            {
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public double InjectionNoise
    {
        get => _injectionNoise;
        set
        {
            if (SetField(ref _injectionNoise, value))
            {
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public double LifeOpacity
    {
        get => _lifeOpacity;
        set
        {
            if (SetField(ref _lifeOpacity, value))
            {
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public double ThresholdMin
    {
        get => _thresholdMin;
        set
        {
            if (SetField(ref _thresholdMin, value))
            {
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public double ThresholdMax
    {
        get => _thresholdMax;
        set
        {
            if (SetField(ref _thresholdMax, value))
            {
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public bool InvertThreshold
    {
        get => _invertThreshold;
        set
        {
            if (SetField(ref _invertThreshold, value))
            {
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public double RgbHueShiftDegrees
    {
        get => _rgbHueShiftDegrees;
        set
        {
            if (SetField(ref _rgbHueShiftDegrees, value))
            {
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public double RgbHueShiftSpeedDegreesPerSecond
    {
        get => _rgbHueShiftSpeedDegreesPerSecond;
        set
        {
            if (SetField(ref _rgbHueShiftSpeedDegreesPerSecond, value))
            {
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public double AudioFrequencyHueShiftDegrees
    {
        get => _audioFrequencyHueShiftDegrees;
        set
        {
            if (SetField(ref _audioFrequencyHueShiftDegrees, value))
            {
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public SimulationEffectSettings Effects { get; set; } = new();

    private double _datamoshFeedback = 0.15;
    public double DatamoshFeedback
    {
        get => _datamoshFeedback;
        set
        {
            if (SetField(ref _datamoshFeedback, Math.Clamp(double.IsFinite(value) ? value : 0, 0, 0.98)))
                OnPropertyChanged(nameof(Details));
        }
    }

    private double _datamoshDisplacement = 0;
    public double DatamoshDisplacement
    {
        get => _datamoshDisplacement;
        set
        {
            if (SetField(ref _datamoshDisplacement, Math.Clamp(double.IsFinite(value) ? value : 0, 0, 1)))
                OnPropertyChanged(nameof(Details));
        }
    }

    private int _datamoshBlockSize = 16;
    public int DatamoshBlockSize
    {
        get => _datamoshBlockSize;
        set
        {
            if (SetField(ref _datamoshBlockSize, Math.Clamp(value, 1, 512)))
                OnPropertyChanged(nameof(Details));
        }
    }

    public int PixelSortCellWidth
    {
        get => _pixelSortCellWidth;
        set
        {
            int normalized = Math.Clamp(value, 1, 4096);
            if (SetField(ref _pixelSortCellWidth, normalized))
            {
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public int PixelSortCellHeight
    {
        get => _pixelSortCellHeight;
        set
        {
            int normalized = Math.Clamp(value, 1, 4096);
            if (SetField(ref _pixelSortCellHeight, normalized))
            {
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public ObservableCollection<LayerEditorSimulationReactiveMapping> ReactiveMappings
    {
        get => _reactiveMappings;
        set
        {
            if (!ReferenceEquals(_reactiveMappings, value))
            {
                _reactiveMappings.CollectionChanged -= ReactiveMappingsChanged;
                _reactiveMappings = value ?? new ObservableCollection<LayerEditorSimulationReactiveMapping>();
                _reactiveMappings.CollectionChanged += ReactiveMappingsChanged;
                RefreshMappingOptions();
                OnPropertyChanged();
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public LayerEditorSimulationLayer? Parent
    {
        get => _parent;
        set => SetField(ref _parent, value);
    }

    public ObservableCollection<LayerEditorSimulationLayer> Children
    {
        get => _children;
        set
        {
            if (!ReferenceEquals(_children, value))
            {
                _children = value ?? new ObservableCollection<LayerEditorSimulationLayer>();
                OnPropertyChanged();
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetField(ref _isExpanded, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    public bool IsGroup => Kind == LayerEditorSimulationItemKind.Group;

    public bool IsLifeLayer => !IsGroup && LayerType == LayerEditorSimulationLayerType.Life;
    public bool SupportsLifeThresholds => LifeMode != "Bitwise";
    public bool SupportsHue => !IsLifeLayer || LifeMode != "NaiveGrayscale";
    public string LifeControlHint => LifeMode == "Bitwise"
        ? "Bitwise evolves 24 RGB bit planes. Threshold, injection mode and binning do not apply; Dropout still controls incoming cells."
        : "Threshold selects incoming cells; it does not erase existing Life. Dropout removes a fraction of incoming cells. Hue applies in RGB modes.";

    public bool IsPixelSortLayer => !IsGroup && LayerType == LayerEditorSimulationLayerType.PixelSort;

    public bool IsDatamoshLayer => !IsGroup && LayerType == LayerEditorSimulationLayerType.Datamosh;

    public bool IsParticleErosionLayer => !IsGroup && LayerType == LayerEditorSimulationLayerType.ParticleErosion;
    public bool IsRippleFieldLayer => !IsGroup && LayerType == LayerEditorSimulationLayerType.RippleField;
    public bool IsChromaticMemoryLayer => !IsGroup && LayerType == LayerEditorSimulationLayerType.ChromaticMemory;
    public bool IsEdgeDetectLayer => !IsGroup && LayerType == LayerEditorSimulationLayerType.EdgeDetect;
    public bool IsContourCurrentLayer => !IsGroup && LayerType == LayerEditorSimulationLayerType.ContourCurrent;
    public bool IsFeedbackKaleidoscopeLayer => !IsGroup && LayerType == LayerEditorSimulationLayerType.FeedbackKaleidoscope;
    public bool IsFluidInkLayer => !IsGroup && LayerType == LayerEditorSimulationLayerType.FluidInk;
    public bool IsTimeDisplacementLayer => !IsGroup && LayerType == LayerEditorSimulationLayerType.TimeDisplacement;
    public bool IsReactionDiffusionLayer => !IsGroup && LayerType == LayerEditorSimulationLayerType.ReactionDiffusion;
    private bool IsPerformanceSimulationLayer => !IsGroup && (LayerType is LayerEditorSimulationLayerType.Faultline or LayerEditorSimulationLayerType.MagnetChoir or LayerEditorSimulationLayerType.Stampede or LayerEditorSimulationLayerType.InkTrap);
    public string TypeLabel => SimulationEffectSettings.DisplayName(LayerType.ToString());

    public string KindLabel => IsGroup ? "Sim Group" : TypeLabel;
    public bool IsSwitcherChild => false;
    public bool IsLiveSwitchChild => false;
    public bool CanGoLive => false;

    public string TreeLabel => string.IsNullOrWhiteSpace(Name)
        ? (IsGroup ? "Sim Group" : TypeLabel)
        : Name;

    public string Details => IsGroup
        ? $"{(Enabled ? "Enabled" : "Disabled")} | {Children.Count} item{(Children.Count == 1 ? string.Empty : "s")}"
        : IsFluidInkLayer || IsTimeDisplacementLayer || IsReactionDiffusionLayer || IsFeedbackKaleidoscopeLayer || IsParticleErosionLayer || IsRippleFieldLayer || IsChromaticMemoryLayer || IsContourCurrentLayer || IsEdgeDetectLayer || IsPerformanceSimulationLayer
            ? $"{(Enabled ? "Enabled" : "Disabled")} | {TypeLabel} | {BlendMode} | Opacity {LifeOpacity:P0} | Reactive {ReactiveMappings.Count}"
        : IsDatamoshLayer
            ? $"{(Enabled ? "Enabled" : "Disabled")} | Datamosh | {BlendMode} | Feedback {DatamoshFeedback:P0} | Displacement {DatamoshDisplacement:P0} | Block {DatamoshBlockSize}px | Reactive {ReactiveMappings.Count}"
            : LayerType == LayerEditorSimulationLayerType.PixelSort
            ? $"{(Enabled ? "Enabled" : "Disabled")} | Pixel Sort | {BlendMode} | Cell {PixelSortCellWidth}x{PixelSortCellHeight} | Opacity {LifeOpacity:P0} | Hue {RgbHueShiftDegrees:0.#}deg {RgbHueShiftSpeedDegreesPerSecond:+0.#;-0.#;0}deg/s | Reactive {ReactiveMappings.Count}"
            : $"{(Enabled ? "Enabled" : "Disabled")} | {InputFunction} | {BlendMode} | {LifeMode} | {BinningMode} | Dropout {InjectionNoise:P0} | Opacity {LifeOpacity:P0} | Hue {RgbHueShiftDegrees:0.#}deg {RgbHueShiftSpeedDegreesPerSecond:+0.#;-0.#;0}deg/s | Reactive {ReactiveMappings.Count} | {InjectionMode} | Th {ThresholdMin:P0}-{ThresholdMax:P0}{(InvertThreshold ? " inv" : string.Empty)}";

    public IReadOnlyList<LayerEditorOption> BlendModeOptions => LayerEditorOptions.BlendModes;
    public IReadOnlyList<LayerEditorOption> InputFunctionOptions => LayerEditorOptions.SimulationInputFunctions;
    public IReadOnlyList<LayerEditorOption> InjectionModeOptions => LayerEditorOptions.SimulationInjectionModes;
    public IReadOnlyList<LayerEditorOption> LifeModeOptions => LayerEditorOptions.SimulationLifeModes;
    public IReadOnlyList<LayerEditorOption> BinningModeOptions => LayerEditorOptions.SimulationBinningModes;

    public void NotifyDetailsChanged()
    {
        OnPropertyChanged(nameof(Details));
        Parent?.NotifyDetailsChanged();
    }
}
