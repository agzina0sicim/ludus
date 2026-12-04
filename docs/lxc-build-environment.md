<a name="lxc-net-initialisierung-als-build-benutzer"></a>

# LXC build environment for .NET

During an installation on Debian 13, `dotnet restore` failed with a `System.IO.IOException` for `NuGet-Migrations`. The frontend build had succeeded, and the installer had yet to create the systemd unit. Both `/tmp` and `/dev/shm` had mode `1777`. A follow-up test as `ludus-build` with dedicated home, XDG, and temporary directories successfully reported SDK version `10.0.404`.

The installer now passes these paths to every build command and checks `dotnet --version` before building the frontend. The successful test narrowed the problem down to the build environment. The exact path responsible for blocking mutex access remains unconfirmed. Keep the system's shared temporary directories intact and retain their permissions. On Linux, .NET 10 uses `/tmp` for named mutexes regardless of `TMPDIR`.

<a name="bestehenden-checkout-im-lxc-korrigieren"></a>

## Patch an existing checkout in LXC

This patch targets the installer from release 0.1.0. It adds the same user directories to the existing build block and backs up the original script. Run it as root inside the LXC container if you are still using that installer.

```bash
cd /root/Ludus
if ! grep -q '# Ludus build-home fix' install-lxc.sh; then
    sed -i.before-build-env-fix '/^[[:space:]]*cd "\$1\/source"$/a\
            # Ludus build-home fix\
            export HOME="$1/home" TMPDIR="$1/tmp" XDG_RUNTIME_DIR="$1/runtime"\
            export XDG_CONFIG_HOME="$1/home/.config" XDG_DATA_HOME="$1/home/.local/share" XDG_CACHE_HOME="$1/cache"\
            mkdir -p "$HOME" "$TMPDIR" "$XDG_RUNTIME_DIR" "$XDG_CONFIG_HOME" "$XDG_DATA_HOME" "$XDG_CACHE_HOME"\
            chmod 0700 "$HOME" "$TMPDIR" "$XDG_RUNTIME_DIR"\
            dotnet --version || exit $?
' install-lxc.sh
fi
bash -n install-lxc.sh
```

Run the same installation again.

```bash
bash install-lxc.sh --media-dir /data --uid 1000 --gid 1000 --bind 0.0.0.0
```

The installer reuses the existing users and directories. Check `systemctl status ludus` and access to port 8080 after the build and service activation succeed. Reconcile this local patch with the corrected installer the next time you update the checkout.

The change passed Bash, ShellCheck, and regression tests for the supplied directory paths. The SDK started successfully in the affected LXC container. A full installation run remains to be verified.
