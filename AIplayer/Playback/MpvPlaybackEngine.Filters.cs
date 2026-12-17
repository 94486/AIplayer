using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices;
using AIplayer.Diagnostics;
using AIplayer.Settings;
using AIplayer.Subtitle.Writing;

namespace AIplayer.Playback;

public sealed partial class MpvPlaybackEngine
{
    private void ConfigureRtxVideoSuperResolutionOption(RtxVideoSuperResolutionMode mode)
    {
        _rtxVideoSuperResolutionMode = mode;
        _rtxVideoSuperResolutionFilterApplied = false;
        if (mode == RtxVideoSuperResolutionMode.Off)
        {
            RtxVideoSuperResolutionStatus = "Disabled";
            return;
        }

        // The filter is intentionally attached at the first PlaybackRestart event.
        // Pre-initializing d3d11vpp here races AV1/D3D11VA surface negotiation and can
        // leave libmpv on the first frame with a stalled video clock.
        RtxVideoSuperResolutionStatus = "NVIDIA RTX Video Super Resolution will be applied after the decoder is ready.";
    }

    private void ConfigureHdrOutputOption(HdrOutputMode mode)
    {
        var configured = TrySetOption("target-colorspace-hint", HdrOutputOptions.GetColorspaceHint(mode));
        // target mode adapts HDR to the active display capabilities instead of blindly
        // forwarding source mastering metadata. D3D11 auto selects a 10-bit swap chain
        // and the desktop color space when Windows HDR is enabled.
        TrySetOption("target-colorspace-hint-mode", "target");
        TrySetOption("d3d11-output-format", "auto");
        TrySetOption("d3d11-output-csp", "auto");
        HdrOutputStatus = configured ? DescribeHdrOutput(mode) : "Unavailable: this renderer or libmpv build does not support HDR color-space signaling.";
    }

    private static string DescribeHdrOutput(HdrOutputMode mode) => mode switch
    {
        HdrOutputMode.Off => "Disabled; HDR sources are rendered without display color-space signaling.",
        HdrOutputMode.Auto => "Automatic; HDR metadata and a 10-bit D3D11 swap chain are negotiated when supported by Windows and the active display.",
        HdrOutputMode.On => "Forced; libmpv always requests display color-space signaling.",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    private void ApplyDolbyVisionCompatibilityFallbackIfNeeded()
    {
        if (_context == 0 || _dolbyVisionCompatibilityEvaluated) return;
        var profile = GetInt("current-tracks/video/dolby-vision-profile");
        if (profile is null) return;

        _dolbyVisionCompatibilityEvaluated = true;
        if (!DolbyVisionCompatibilityFallback.IsRequired(profile))
        {
            DolbyVisionCompatibilityStatus = $"Not required for Dolby Vision Profile {profile}.";
            return;
        }

        try
        {
            MpvInterop.Command(_context, "vf", "add", DolbyVisionCompatibilityFallback.BuildFilter(profile.Value));
            _dolbyVisionCompatibilityFilterApplied = true;
            DolbyVisionCompatibilityStatus = profile == DolbyVisionCompatibilityFallback.SdrBaseLayerProfile
                ? "Active: Dolby Vision Profile 4 is using its SDR Rec.709 base layer."
                : "Active: Dolby Vision Profile 8 is using its tagged compatible base layer.";
        }
        catch (MpvException exception)
        {
            _dolbyVisionCompatibilityFilterApplied = false;
            DolbyVisionCompatibilityStatus = $"Unavailable: {exception.Message}";
        }
    }

    private void RemoveDolbyVisionCompatibilityFilter()
    {
        if (_dolbyVisionCompatibilityFilterApplied && _context != 0)
        {
            try { MpvInterop.Command(_context, "vf", "remove", $"@{DolbyVisionCompatibilityFallback.Label}"); }
            catch (MpvException swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
        }

        _dolbyVisionCompatibilityFilterApplied = false;
        _dolbyVisionCompatibilityEvaluated = false;
        DolbyVisionCompatibilityStatus = "Not active.";
    }

    private void ApplyRtxVideoSuperResolutionFilter()
    {
        if (_context == 0 || _rtxVideoSuperResolutionMode == RtxVideoSuperResolutionMode.Off || _rtxVideoSuperResolutionFilterApplied) return;
        var dolbyVisionProfile = GetInt("current-tracks/video/dolby-vision-profile");
        var transferFunction = GetString("video-dec-params/gamma");
        if (!RtxVideoSuperResolutionFilter.ShouldApply(_rtxVideoSuperResolutionMode, dolbyVisionProfile, transferFunction))
        {
            RtxVideoSuperResolutionStatus = "Skipped for HDR or Dolby Vision content to preserve 10-bit color metadata.";
            return;
        }
        var filter = RtxVideoSuperResolutionFilter.Build(_rtxVideoSuperResolutionMode);
        if (filter is null) return;
        try
        {
            MpvInterop.Command(_context, "vf", "add", filter);
            _rtxVideoSuperResolutionFilterApplied = true;
            var codec = GetString("video-codec") ?? "video";
            var decoder = GetString("hwdec-current") ?? "software";
            RtxVideoSuperResolutionStatus = $"NVIDIA RTX Video Super Resolution configured for {codec} / {decoder}; per-frame activation remains driver controlled.";
        }
        catch (MpvException exception)
        {
            _rtxVideoSuperResolutionFilterApplied = false;
            RtxVideoSuperResolutionStatus = $"Unavailable: {exception.Message}";
        }
    }

    private void RemoveRtxVideoSuperResolutionFilter()
    {
        if (!_rtxVideoSuperResolutionFilterApplied || _context == 0) return;
        try { MpvInterop.Command(_context, "vf", "remove", $"@{RtxVideoSuperResolutionFilter.Label}"); }
        catch (MpvException swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
        finally { _rtxVideoSuperResolutionFilterApplied = false; }
    }
}
