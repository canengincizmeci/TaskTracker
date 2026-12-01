# Production file scanning

Task attachment uploads require a clean ClamAV verdict. The API returns HTTP 503 with `file_scan_unavailable` if its scanner is disabled, unreachable, times out, or returns an unexpected result. The API's `/health` reports application liveness. A successful scanner PING verifies connectivity and readiness. An authenticated staging upload verifies the full path.

For the Ubuntu systemd topology, provision `clamav-daemon` and its maintained signature updates. In the active `clamd.conf`, configure `TCPSocket 3310` and `TCPAddr 127.0.0.1`. Review existing `TCPAddr` entries because ClamAV accepts multiple bindings. Keep the port private. Apply [the scanner drop-in example](tasktracker-file-scanning.conf.example) to the API unit once the daemon is ready, using the normal approved configuration release procedure. The stock application settings leave the scanner disabled until deployment config supplies a host and enables it. The production Compose file already enables the scanner on the private `scanner` network at `clamav:3310`. Use that service address from the API container. [ClamAV connection and streaming protocol](https://docs.clamav.net/manual/Usage/ClamdProtocol.html) · [Ubuntu clamd configuration](https://manpages.ubuntu.com/manpages/noble/man5/clamd.conf.5.html)

For a Compose incident, substitute the deployed project name, checkout and environment file in the helper below. These checks read status and send a PING without uploading data.

```sh
tt() { docker compose --project-name tasktracker-prod --env-file /etc/tasktracker/compose.env -f compose.production.yaml "$@"; }
tt ps -a api clamav
tt exec -T clamav /usr/local/bin/clamdcheck.sh
tt exec -T api printenv TaskFiles__Scanner__Enabled TaskFiles__Scanner__Host TaskFiles__Scanner__Port
tt exec -T api getent hosts clamav
tt exec -T api timeout 5 bash -c 'exec 3<>/dev/tcp/clamav/3310; printf "zPING\0" >&3; IFS= read -r -d "" reply <&3 && test "$reply" = PONG && printf "PONG\n"'
docker inspect --format '{{.State.Status}} OOM={{.State.OOMKilled}} Restarts={{.RestartCount}}' "$(tt ps --all --quiet clamav)"
tt logs --since 30m --tail 100 clamav
tt logs --since 30m --tail 200 api | grep -E 'ClamAV scan timed out|ClamAV scanner at|ClamAV returned|File scanner could not verify'
```

For systemd, substitute the deployed API unit name. The process environment check prints only the three named nonsecret scanner settings. If a mounted configuration provider or command-line override is in use, review the effective scanner keys locally and keep the full configuration private.

```sh
systemctl is-active <api-unit> clamav-daemon clamav-freshclam
systemctl show --property=MainPID --value <api-unit>
sudo cat /proc/<api-pid>/environ | tr '\0' '\n' | grep -E '^TaskFiles__Scanner__(Enabled|Host|Port)='
ss -ltn 'sport = :3310'
printf 'zPING\0' | nc -w 5 127.0.0.1 3310 | tr '\0' '\n'
journalctl -u clamav-daemon -u clamav-freshclam --since '30 minutes ago' --lines 100 --no-pager
```

If the daemon PING fails, check startup, signature loading and OOM/restarts first. If only the API-side PING fails, check service DNS, network membership and the effective scanner host and port. If both PINGs pass, correlate the failed upload with API timeout or scanner-response warnings and the daemon's stream limit. Task files are limited to 20 MiB by default and the single-file multipart request to 21 MiB. ClamAV's effective stream and file limits must cover the accepted file size. Keep scanning required while diagnosing and confirm a clean upload and rejection of the official EICAR fixture in staging before closing the incident.
