# Install a prebuilt macOS app bundle

`AppleMacAppDeploymentService.DeployBundleAsync` installs an already built app
without requiring an Xcode project or initiating a build. It shares snapshots,
copy verification, installation locking and atomic replacement with local Apple
deployment. It does not sign, notarize or publish the app.

Approve the complete staged bundle before applying it:

```csharp
var hash = AppleMacAppDeploymentService.GetBundleSha256(stagedAppPath);
// Retain this hash for review before installation.
var service = new AppleMacAppDeploymentService();
var result = await service.DeployBundleAsync(
    stagedAppPath,
    approvedHash,
    new AppleMacAppDeploymentRequest {
        InstallRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Applications")
    });
```

The installer consumes a private snapshot and rejects a changed approved hash.
Build-specific fields on the request are unused. Set `Launch = false` to install
only. Launch requires the current console user's account and GUI domain; this API
does not provide cross-user access or invoke sudo.

Before replacement, the service requests termination of the current app after
checking its bundle, executable, PID and process start time. It refuses to stop another
installation of the same bundle ID. It then refreshes Launch Services and uses a
new, fresh launch. This avoids reopening a moved-aside copy of an app.

The start time comes from the kernel, so an app started at login by a LaunchAgent
can be replaced too. The new copy is started with `open` and is not the launchd
job's process: a `RunAtLoad` agent stays loaded and takes over again at the next
login. Run `launchctl kickstart gui/<uid>/<label>` after quitting the new copy to
hand it back sooner.

Unload an agent that uses `KeepAlive` with `launchctl bootout` before deploying.
Otherwise launchd restarts the old copy as soon as it quits, which holds the
installation or leaves two copies running. Afterwards, even if the deployment
failed, quit any copy that is still running and then bootstrap the agent, which
starts its own.

An exit code from `open` does not establish a successful launch. The service checks
the running app's paths and compares the mapped executable's device/inode with
the installed file. It also verifies the executable hash against the approved
snapshot. `AppleMacAppBundleDeploymentResult` exposes that PID, path, hash and
file identity. `Succeeded` requires this evidence when launch was requested.
Contained executable links are resolved consistently for the running path and
the installed file's device/inode; the link's own inode is not execution proof.

An app that refuses termination holds installation. A launch that exits before
verification, opens another copy or maps a different inode fails verification.
The installed app remains available for diagnosis; the service does not force
quit a different installation or silently restore an older executable after a
launch failure.
