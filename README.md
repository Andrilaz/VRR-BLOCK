# VRR Block

VRR Block is a lightweight Windows utility for reducing variable refresh rate (VRR) flicker and uneven motion in GPU-accelerated desktop apps. It currently supports **NVIDIA GPUs only**.

## Why desktop apps can trigger VRR

More desktop apps use the GPU to render their interfaces. On Windows, a Direct3D app that uses the DXGI flip model can reach **Independent Flip** when its swap chain, window, and display configuration allow it. Multiplane overlays (MPO) give eligible windowed content another path to Independent Flip by letting the display hardware scan it out on a separate plane. **Fullscreen G-SYNC** can engage in a desktop window using **Independent Flip** because its frames bypass DWM composition.

Desktop apps often stop presenting frames when the interface is idle to save GPU time and power. When rendering resumes, frame delivery can alternate between long gaps and short bursts. The resulting refresh-rate swings can cause brightness flicker on susceptible displays, and uneven frame pacing can make scrolling or animations feel choppy.

## How it works

VRR Block disables **G-SYNC** for the selected application by setting `VRR_APP_OVERRIDE_ID` to `FORCE_OFF` in its NVIDIA driver profile. The change applies to that application.

## Usage

1. Run `VRRBlock.exe` on 64-bit Windows 10 or 11 with .NET Framework 4.8 and an NVIDIA driver. Approve the administrator prompt so the utility can update driver profiles.
2. Select a running app or choose **Add EXE…**. Click **Disable G-SYNC**, then restart the selected app and check whether the flicker or stutter improves.
3. Use **Verify** to check the driver profile or **Roll back** to restore the original settings.

Search clears checkboxes for hidden applications. Check the selection count before applying changes.

## Recovering settings

**Recreate missing profiles when VRR Block starts** runs when you open the app. It does not enable Windows autostart. This option and **Restore missing** only recreate missing profiles originally created by VRR Block. A changed or cleared override on an existing profile may be a manual edit. It is flagged for review and left untouched by automatic recovery. Review the profile before using **Reapply**. For older entries, use **Reapply** to migrate or **Roll back** to restore the saved settings.

Rollback is confirmed in a fresh driver session. If it remains unconfirmed, use **Verify** and review the row tooltip before retrying.

The previous journal is kept in `%LOCALAPPDATA%\VRRBlock\log-v2.json.bak`. If the journal is unreadable, writes are disabled. Close VRR Block, preserve both files, check the backup, then copy it to `log-v2.json` and run **Verify**. The backup can be one save behind.

## Tests

On Windows with the .NET Framework 4.8 targeting pack and a current .NET SDK, run `dotnet run --project tests/Tests.csproj`. Tests use an in-memory driver and a temporary journal. They require neither an NVIDIA GPU nor elevation.
