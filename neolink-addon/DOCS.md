# Neolink.NET

Bridges Reolink cameras that speak the Baichuan protocol (port 9000) into
RTSP streams, a full web UI with recording and review, and native Home
Assistant entities over MQTT.

## Quick start

1. **Add your camera(s)** in the *Configuration* tab:

   ```yaml
   cameras:
     - name: Driveway
       address: 192.168.1.100
       username: admin
       password: my-camera-password
   ```

   Give each camera a DHCP reservation in your router: the add-on connects
   by IP. `always_on: true` keeps a battery camera streaming around the clock
   (drains the battery; pair with solar/USB power).

2. **Start the add-on**, then click **OPEN WEB UI**. The first visit asks you
   to create the admin account; after that you have the camera wall, event
   review strip and timeline.

3. **Home Assistant entities** (optional but recommended): install the
   **Mosquitto broker** add-on and the **MQTT** integration if you don't have
   them yet. Neolink wires itself to the broker automatically at every start,
   no addresses, no credentials to copy. Each camera appears as a device with
   motion/person/vehicle/animal (and smart detection) sensors, doorbell press
   events, battery, an on-demand **Record** switch, a **Recording** status
   sensor, and more, depending on what the camera supports.

That's the whole setup.

## Recordings

Detection events (with pre-roll) are recorded to `/media/neolink`, so clips
show up in Home Assistant's **media browser** (Media → My media → neolink) as
well as in Neolink's own review strip and timeline. Retention, per-camera
switches, event-type filters and capture schedules are managed in the web UI
(camera ⚙ → RECORDING).

### Tiered storage & archiving (BETA)

Two optional extra locations can be added to the `recording` section of
`config.json` (reachable via the Samba/SSH add-ons, plain JSON edits keep
the add-on's config merging working):

- `"clips_path"`: a fast tier where new event clips are written (24/7
  footage stays on the main path).
- `"archive_path"`: a cold tier that unlocks per-camera **Archive** switches
  in the web UI (camera ⚙ → RECORDING): footage whose retention expires is
  *moved* there instead of deleted, and stays playable in Events and the
  timeline.

Point either at a NAS share added under **Settings → System → Storage**
(`/media/<name>` or `/share/<name>`) and restart the add-on. The Monitor
page shows every configured location's free space, and the web UI warns at
90% used / halts recording cleanly when a disk is actually full.

### Recording to a NAS

Add the share in Home Assistant first: **Settings → System → Storage → Add
network storage** (SMB or NFS). A share added with usage **Media** appears at
`/media/<share-name>`, one added as **Share** at `/share/<share-name>`, both
are visible to this add-on. Then point the recording path at it in Neolink's
web UI (⚙ server settings → RECORDING → storage path), e.g.
`/media/nvr/neolink`, and restart the add-on. Retention management follows
the path, only Neolink's own folders there are ever cleaned up. The path is
written to `config.json` on first start only, so your choice is never
overwritten by add-on restarts or updates.

## RTSP for Frigate, VLC & friends

Every camera is restreamed at:

```
rtsp://<home-assistant-ip>:8654/<camera-name>            (main stream)
rtsp://<home-assistant-ip>:8654/<camera-name>/subStream  (sub stream)
```

## How configuration is layered

The add-on generates and maintains `config.json` in the add-on's config
folder (`/addon_configs/…_neolink/`, reachable via the Samba/SSH add-ons).
The rules, designed so nothing you set ever gets lost:

- **Neolink's web UI is the camera editor** (⚙ → Server settings → Cameras):
  it holds every field, and it is where cameras are added, changed and
  deleted. The add-on's `cameras` option is a head start for a brand-new
  install, not a mirror of that list: **cameras added in the web UI never
  appear on the Options page**, so an empty options list beside working
  cameras is normal, not a lost configuration. The add-on log says which list
  is in play at every start.
- Where both know a camera (matched by name, case-insensitively), the options
  **win for the fields you actually set** at every start; blanks and untouched
  toggles change nothing, so everything else the web UI holds survives. To
  turn an option like UDP or wake capture back **off**, use the web UI:
  Home Assistant stores an untouched toggle as `false`, and honouring that
  would silently revert the web UI at every boot.
- Removing a camera from the options does **not** delete it; the web UI's
  Delete does. Delete it in both, or it returns on the next start.
- With **Automatic MQTT setup** on, only the broker *connection* fields are
  refreshed at start: `base_topic`, `stats_interval` and everything else you
  set in the web UI survive. Turn it off to point at your own broker.
- Every other setting (ports, recording, users, UI) belongs to the web UI's
  server settings and `config.json`: the add-on never touches them.
- If you hand-edit `config.json` with `//` comments, the add-on stops merging
  entirely and runs the file exactly as you wrote it.

## Wake hints for battery cameras (experimental)

Wake hints tell Neolink the moment a sleeping battery camera fires a real
event, so it connects right away instead of guessing from the camera's
background wakes. The recipes are in the project's
[battery camera guide](https://github.com/borexola/neolink.net/blob/main/docs/battery-cameras.md);
under the add-on, the difference is which ports reach it.

- **HTTP hints work as they are.** `POST /api/cameras/{name}/wake-hint`
  runs on 8655, so a Home Assistant automation (an external PIR sensor, say)
  can send hints with no extra ports.
- **Router hints need a port switched on.** The syslog listener (UDP 5140)
  and the push decoy (TCP 8443) are off by default. To use one:
  1. In this add-on's **Network** section, type a host port next to
     `5140/udp` or `8443/tcp`, and restart the add-on.
  2. In Neolink's web UI (Server settings → General → Wake hints), set the
     matching source: syslog port **5140**, or push ports **8443**. These
     are the ports *inside* the add-on: keep them as they are even if you
     picked a different host port in step 1.
  3. Point the router at the Home Assistant host's IP and the **host** port
     from step 1.
- Use the NAT-redirect recipe for the push decoy. The DNS-override recipe
  needs the camera to reach the host directly on 443 (and optionally 53),
  ports a Home Assistant box often has in use, so the add-on does not map them.
- The **Hint trust window** in the same settings section works with any of
  these sources.
- The beta add-on publishes no ports at all (it installs alongside the
  stable one), so only HTTP hints reach it.

## Optional OIDC sign-in ("Sign in with …")

Neolink can add a second door next to local login, backed by any OpenID
Connect provider (Keycloak, Authentik, Pocket ID…). It is **off by default**
and additive: local login, first-run setup, admin reset and RTSP auth are
unchanged. Full field reference and identity-mapping rules live in
[docs/configuration.md](../docs/configuration.md#sign-in-with-your-own-identity-provider-oidc-optional).

Two pieces, both on the add-on's Options page or in `config.json`:

1. **The `ui.oidc` block** goes in `config.json` (the add-on never manages it,
   so put it wherever your cameras live — see "How configuration is layered"):

   ```json
   "ui": {
     "oidc": {
       "enabled": true,
       "authority": "https://auth.example.com/realms/neolink",
       "client_id": "neolink",
       "display_name": "Company SSO",
       "provision_users": true
     }
   }
   ```

2. **The client secret** is the `oidc_client_secret` option (a `password` field,
   masked in the UI). It reaches the app as an environment variable and is
   **never written into `config.json`**, never returned by the API and never
   logged. Leave it empty while `"enabled"` is false; if `"enabled"` is true
   and the secret is missing, neolink refuses to start until it is set — a
   sign-in boundary that was asked for must not silently fall back to local
   passwords only.

Register a **confidential** ("web app") client at your provider with its
redirect URI pointed at this add-on's public address plus `/signin-oidc`.
Because the flow issues secure, cross-site cookies, serve the UI over
`https` (the Home Assistant reverse proxy's TLS works; plain `http` on a LAN
IP will not complete the callback).

## Troubleshooting

- **"Restart service" in the web UI stops the add-on and it stays down**:
  enable the add-on's **Watchdog** toggle (this add-on's Info page). The
  restart button works by exiting the process; the Watchdog is what starts
  it again.
- **"no MQTT broker service found" in the log**: install the Mosquitto
  broker add-on (Settings → Add-ons), then restart this add-on.
- **Camera shows offline**: verify the IP, and that the camera works in the
  Reolink app from the same network. Battery cameras sleep: they are
  unreachable until PIR motion or the app wakes them (see the battery cameras guide in
  the project's docs).
- **Port conflict on 8654/8655**: change the host ports in the add-on's
  Network section; the web UI keeps working through **OPEN WEB UI**.
- **A UDP-only battery camera (`"udp": true`) never connects**: these need
  host networking, which this add-on does not use. Install the **Neolink.NET
  (host network)** add-on from the same store instead; its Documentation tab
  has the steps for moving your settings across.

Project docs, issues and source: https://github.com/borexola/neolink.net
