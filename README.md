# VRR Block

VRR Block is a lightweight Windows utility for reducing variable refresh rate (VRR) flicker and uneven motion in GPU-accelerated desktop apps. It currently supports **NVIDIA GPUs only**.

## Why desktop apps can trigger VRR

More desktop apps use the GPU to render their interfaces. On Windows, a Direct3D app that uses the DXGI flip model can reach **Independent Flip** when its swap chain, window, and display configuration allow it. Multiplane overlays (MPO) give eligible windowed content another path to Independent Flip by letting the display hardware scan it out on a separate plane. The NVIDIA driver can treat Independent Flip as fullscreen for G-SYNC, so even a desktop window can engage VRR with **Full screen mode** selected.

Desktop apps often stop presenting frames when the interface is idle to save GPU time and power. When rendering resumes, frame delivery can alternate between long gaps and short bursts. The resulting refresh-rate swings can cause brightness flicker on susceptible displays, and uneven frame pacing can make scrolling or animations feel choppy.

## How it works

VRR Block sets **VSync ½** (`VSYNCMODE_FLIPINTERVAL2`) in the selected application's NVIDIA driver profile. This is a per-app workaround. Its effect depends on how the app presents frames and how the driver and display handle them.

## Usage

1. Run `VRRBlock.exe` on 64-bit Windows 10 or 11 with .NET Framework 4.8 and an NVIDIA driver. Approve the administrator prompt so the utility can update driver profiles.
2. Select a running app or choose **Add EXE…**. Click **Enable VSync ½**, then restart the selected app and check whether the flicker or stutter improves.
3. Use **Verify** to check the driver profile or **Roll back** to restore the original settings.

The change log is checked at startup. Enable **Restore reset profiles on startup** if you want VRR Block to reapply settings after a driver reset.
