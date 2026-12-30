# Changelog

Release notes for Neolink.NET. Releasing works by tagging `vX.Y.Z`: the docker
workflow bakes the tag into the app as its version (see "Versioning & releases"
in docs/development.md). Paste the matching section below into the GitHub release.

## 1.2.10

### Added

- **Opt-in instant timeline scrubbing.** A new per-camera *Instant timeline scrubbing* toggle under *Recording → Continuous (24/7)* (off by default, sub-stream cameras only) saves one sub-stream keyframe every few seconds in a compact sidecar index for instant frame preview while dragging the Timeline.
- **Viewer accounts that can only watch.** An account set to "Viewer (read-only)" under Users sees live video, recordings and events and can download them, but changes nothing (#95).
- **Identity-provider sign-in for the mobile app.** The app can sign in through the same provider as the web page, using the phone's browser and a one-time code; the provider settings do not change.
- **The web app suggests the Android app** on desktop browsers once it has a public release, until dismissed or the account uses it, and lists the phones that use it.
- **The server and the mobile app check that they fit together,** and the phones list counts phones with an older app than the newest release.
- **Phone alerts.** The server sends an alert for each new event by standard Web Push to the devices an account turns them on for. Any account can make the server contact a public push service (Google, ntfy) by registering a phone; the admin can switch phone alerts off under Notifications.

### Changed

- **Clearer footage cards on the Monitor page.** Each camera shows its days of 24/7 footage and events as bars, with archived days in a lighter shade, so cameras are easy to compare.
- **Timeline: Next event goes on to the newest footage after today's last event (#94),** about 20 seconds behind live.
- **Two-way talk ends when the account signs out or loses the camera,** within a few seconds.
- **A camera's AI scene note is shown to the admin only.** Servers without accounts show it as before.

### Fixed

- **Opening one camera and going back to the wall is faster.** Stream switches avoid duplicate connections. On a computer, a recent picture stays visible with "connecting…" while the new video starts.
- **Live video retries immediately when the browser decoder fails.** This cuts the delay opening an H.265 camera in Brave with a full wall and event strip. On cameras that stay awake, the tile uses the sub stream between HD retries and keeps trying HD even if the sub stream goes down.
- **Walls of more than twelve tiles load faster in Chrome, Edge and Brave.** The browser held the last tiles back for up to 5 seconds.
- **An RTSP user listed twice in the config no longer stops the server from starting.** The first entry is used and the log names the other.
- **A damaged audio frame can no longer leave a camera without sound until a restart.**
- **Home Assistant add-on: automatic MQTT turns TLS off again for a plain broker.** A TLS setting left over from another broker stopped the connection.
- **The Events page shows a message when the server can't be reached,** instead of hanging on "Loading...", and recovers by itself.
- **Server settings no longer shows a Recording tab that loads forever** to anyone but the admin, and the Language tab no longer says "Loading..." to them.
- **The Timeline shows the right picture in the recording still being written.** The last minutes of today always played from the start of that file, and playback fell behind.
- **New events appear on an open Timeline within a minute,** without a reload.
- **Today's Timeline has footage right after midnight.** 24/7 recording starts a new file when the day changes, instead of finishing the old one under yesterday.
- **Short recordings can be skipped through in the Home Assistant sidebar.** Finished videos under 4 MB always played from the start there.
- **Deleted events no longer stay in search results** when a large delete is only partly accepted, and events the server kept stay visible.
- **Reolink camera logins never go through a system proxy.**
- **An account that could not be saved can be created again** once the disk is writable, instead of "already exists".
- **Settings files with tokens and keys are private from the first byte written,** and still save on storage that refuses file permissions.
- **Live view keeps playing when a camera changes its resolution or restarts its stream,** instead of going blank for a few seconds.
- **Smaller fixes:** cameras can't be named `.` or `..`, folder fields holding only spaces count as empty, a camera's own event clips accept the RTSP login like other clips, odd numbers from a camera no longer fail a request, and the ingress path check is stricter.

### Security

- **Other websites are kept from watching or controlling a server without accounts** through the browser of someone on your network. One that fakes the server's address (DNS rebinding) still gets in: only accounts protect fully. If a web page of your own on another address uses the API, list it in `ui.cors_origins`.
- **Accounts limited to some cameras no longer see bookmarks made for others.** Bookmarks saved before this version show only to accounts that see every camera.

## 1.2.9

An optional disk limit for recordings, days of footage per camera on the Monitor page, a bigger event player on large screens, and a round of reliability fixes.

### Added

- **An optional disk limit for recordings (#93).** With "Delete the oldest footage when a disk runs low" on, set *Disk limit* in Server settings → Recording (or `recording.disk_limit_percent`, 50 to 99) and the oldest footage starts to go once the recordings volume is that full, never today's or yesterday's. Off by default; on a disk already past the limit, everything above it goes after the next restart, and the web UI estimates how much and asks first.
- **Days of footage per camera on the Monitor page (#93),** 24/7 and events apart, with the oldest day of each and the archive shown separately.
- **A bigger event player on large screens.** The popup opened from the camera wall now grows with the browser window instead of stopping at 1440 pixels wide; phones and smaller windows are unchanged.

### Fixed

- **A camera that puts an empty or non-numeric value in a reply stays connected,** instead of dropping its video, motion and controls and reconnecting.
- **A blank storage path is refused when saving server settings,** instead of being saved and turning recording off at the next start.
- **A refused event delete keeps the dialog open and says why,** instead of closing as if it had worked.
- **H.265 cameras added as generic RTSP get the right video size,** so the browser player works for them.
- **"Continuous retention" in server settings can be cleared again,** back to following the event retention.
- **Cancel on a retention change puts the stored number back in the box,** instead of leaving the rejected one.
- **RTSP clients that reconnect or pause often no longer grow the server's memory over time.**
- **Home Assistant detection sensors no longer miss or repeat an ON/OFF** when a camera's detections arrive close together, or when a battery camera falls asleep right after one.
- **Stopping the container or service now shuts the whole server down cleanly,** instead of closing only the web page until it was killed.

### Changed

- **A stop or restart waits at most 5 seconds for open downloads, down from 30,** so it fits inside Docker's 10 second limit; a download still running after that is cut off.

### Security

- **Saving settings in the web UI no longer widens config.json's file permissions,** so a file only its owner can read stays that way.

## 1.2.8

Telegram notifications through your own bot, notification types per camera, animated previews as a link, HD recordings through Home Assistant ingress, and sign-in hardening.

### Added

- **Telegram notifications.** A new *Telegram* webhook preset sends alerts to a chat through your own bot: paste the bot token, press Connect and send the bot the short code shown to pick the chat, and events arrive with their snapshots or, with the animated preview on, as a GIF that plays in the chat (#87).
- **Notification types per camera.** Under **Notify for** in a camera's settings, pick which detection types send its email, webhook and Telegram notifications; every recorded type notifies until you change it (#89).
- **Animated preview as a link.** The webhook's animated preview can be saved with the event and sent as a signed 24-hour link (`animationUrl` in the JSON body, `{animationUrl}` in templates), instead of or beside the copy in the message; in the message stays the default (#90).
- **Beta add-on on host networking.** A new *Neolink.NET (beta, host network)* Home Assistant add-on runs beta builds for UDP-only battery cameras; it runs instead of your current add-on.

### Fixed

- **The event player shows which recording is really playing.** When the browser cannot play the HD or SD copy and the other one plays instead, the HD/SD buttons and a short note now say so, instead of the chosen button staying lit.
- **Recordings from cameras that overstate their video level play with hardware decoding.** Recordings and the live view carry the H.264 level the picture actually needs, so strict hardware decoders (Chrome or Brave on NVIDIA through VA-API, for one) no longer reject them. Recordings made before the update are corrected as they are served.
- **HD recordings play through Home Assistant ingress.** Finished event clips and Timeline recordings larger than 4 MB failed to load in the Home Assistant sidebar, so events silently played in SD; they now play and seek there (#85).
- **The "15wb" audio packets that newer firmware sends are accepted, as on the OMVI 2i Ultra.** The log no longer repeats the *Media stream desynchronized* warning for each of them (#88).

### Changed

- **Tagged release images, the add-on images and the Windows installer are published only after the self-tests pass.**

### Security

- **Identity-provider sign-in checks the ID token's signature** against the provider's published keys (RS256, PS256, ES256 and their larger sizes), or the client secret for providers that sign with it, such as Authentik without a signing key; unsigned and forged tokens are refused. If the Client secret field in Neolink is empty and the provider has no signing key selected, as Authentik allows, select one at the provider.
- **Sign out ends the session on the server,** so a copied session token stops working, live streams included, instead of staying valid for 30 days.
- **users.json keeps the session-signing secret and the identity-provider client secret encrypted** with the server's secret key, converted on first start. Going back to 1.2.7 afterwards signs everyone out at each restart until an account is saved, and needs the client secret entered again.

## 1.2.7

Sign-in through your own identity provider (OIDC), animated previews on event webhooks, a working spotlight switch on cameras such as the TrackMix PoE, and a wall camera picker that stays inside the window.

### Added

- **Sign in through your own identity provider (OIDC).** Accounts you give a provider login can sign in with Microsoft Entra ID, Authelia, Authentik, Keycloak, Pocket ID or any other OpenID Connect provider instead of a password; set it up under ⚙ → Users → Identity provider (#80).
- **Animated preview on event webhooks.** Switch on *Animated preview of the event (GIF)* and ntfy, Discord and JSON webhooks carry the event as a short moving image that includes the seconds before the detection, from the camera's own copy when there is one (#76).

### Fixed

- **The camera picker on the wall stays inside the window.** Opened near an edge it now moves to fit, and a long camera list scrolls instead of running off the screen (#77).
- **The spotlight switches on and off on cameras such as the TrackMix PoE.** The camera panel has a real *Spotlight* switch next to the automatic night mode, and the Home Assistant spotlight and emergency mode now light the spotlight instead of the status LED, which gets its own Home Assistant switch (#83).

## 1.2.6

Chime silent time in Home Assistant (beta), one-press copy of a detection zone to every detection type, a Timeline that lists quickly after a restart, and a Test connection that waits for sleeping battery cameras.

### Added

- **Chime silent time in Home Assistant (beta).** Each chime paired to a doorbell gets a number entity: set minutes to silence the physical chime, or 0 to let it ring again (thanks to @joeldevnull, #75).
- **Copy a detection zone to every detection type.** On a camera with a zone per type, the zone editor's *Copy … zone to all* button writes the zone as drawn to all of them in one press and shows which took it.

### Changed

- **A day on the Timeline lists quickly after a restart.** Recording lengths are now kept on disk, so the server no longer reads every file again to draw the day.
- **Test connection waits for a sleeping battery camera.** A UDP camera now gets 40 seconds to answer, with a prompt to wake it, and a camera that stays silent gets an explanation of what to try next.

### Fixed

- **The Timeline page no longer opens in the normal layout before switching to Studio mode,** and it shows that it is loading until the cameras are listed.
- **The Monitor page's chart tooltip shows labels as plain text,** so a server the page is pointed at cannot run script in your browser through a disk name.

## 1.2.5

Click-to-move and autotracking in Frigate for Reolink pan/tilt cameras (beta), presets on the pan/tilt pad, AI descriptions over HTTPS from your own CA, and pan/tilt commands that go out at once. One breaking change: the Home Assistant doorbell event now reports `ring` instead of `press`.

### Breaking changes

- **The Home Assistant doorbell event now reports the standard `ring` type instead of `press`,** so automations that check for `event_type: press` must switch to `ring`. This clears Home Assistant's "will stop working in 2027.4" warning and makes its Doorbell rang trigger work; the raw MQTT payload is unchanged.

### Added

- **Click-to-move and autotracking in Frigate for Reolink pan/tilt cameras (beta).** Tick *This camera pans and tilts* in the camera editor and give its lens angle and how long a full pan and tilt take (or `ptz_fov_h` and `ptz_pan_rate` in the config), and its PTZ endpoint takes Frigate's relative moves; zoom lenses also take exact zoom positions.
- **Presets on the video's pan/tilt pad.** The pad's bookmark button lists the camera's saved positions; tap one to send the head there.
- **AI descriptions can reach an LLM whose HTTPS certificate comes from your own CA.** Switch on *Accept self-signed certificates* in Settings → AI, or add the CA to the server's trusted certificates (see the AI descriptions guide).

### Fixed

- **Pan/tilt commands no longer wait behind other camera requests.** A stop from the web UI, Home Assistant or Frigate goes out at once instead of queueing behind a snapshot or an SD-card search, so the head stops when told.
- **Cameras without an HTTP API, such as battery models, now offer the on-screen display settings (camera name and timestamp with their positions, Reolink watermark) and Record audio** when their firmware has them, set over Baichuan; Record audio also appears in Home Assistant.

## 1.2.4

Each lens of a dual-lens camera as its own camera, an rtsp button that copies stream and snapshot links, camera password changes from Neolink, and a log that says why a stream never starts.

### Added

- **Dual-lens cameras (TrackMix, the first Duo): the second lens can be added as its own camera.** Neolink reads the lens count at login, says in the log when a lens has no entry, and Settings → Cameras gets an **Add lens** button that reuses the first entry's address and login. A lens without its own detector (the TrackMix telephoto) records on the first lens's detections.
- **An `rtsp` button in the camera settings dialog copies the camera's RTSP stream link or its snapshot URL.** Pick the stream and, as an admin, the RTSP user to sign in as: the copied link includes that login, which is never shown on screen.
- **Change a camera's login password from Neolink.** Settings → Cameras → edit a Reolink camera → **Change the password on the camera…** writes the new password to the camera, signs in again with it and saves it to `config.json`; no restart.

### Changed

- **A stream that never starts now says why in the log:** the camera never answered the request, accepted it but sent no video, or refused it with a code.

### Fixed

- A camera that reports a wired link is shown as wired, even when it also answers the Wi-Fi signal query.

## 1.2.3

Per-object detection zones and fast camera settings on cameras without an HTTP API, the oldest footage deleted when a disk runs low, and a locked-down admin-password reset.

### Added

- **Delete the oldest footage when a disk runs low** (Server settings → Recording, off by default): once a recording disk is under 2% free (between 2 and 20 GB), the oldest day of footage makes room, 24/7 segments before event clips, across all cameras, so recording never stops. Cameras with the Archive switch on have theirs moved to the archive instead while it has room; the archive itself is never rolled.
- **Per-object detection zones on cameras without an HTTP API** (confirmed on the Argus Solar and Lumus 2K): the zone editor shows and saves the camera's own zones, one tab per object type, and each save is read back from the camera. A zone Neolink kept for such a camera is no longer used.

### Fixed

- **An archive move cut off partway no longer loses the footage:** the next pass redoes the copy instead of taking the partial file for a finished one and deleting the original.
- **The detection-zone editor and live object boxes no longer stall on battery cameras** with "the camera could not be asked". A battery camera with no zones of its own gets one kept by Neolink.
- **Camera settings open in a second or two on cameras without an HTTP API** (Argus, Lumus) instead of about 30 s, and SD browsing and small snapshots no longer wait on it either. A battery camera that does have one is still asked when its `http_address` is set.

### Security

- **The admin-password reset (`reset_admin_password`) only accepts LAN callers, like first-run setup, and turns itself off after one use.** The flag is written back to `false` in config.json, so a reset you forget about no longer leaves the door open.

## 1.2.2

Auto discovery of cameras on the LAN, cameras followed across an IP change, admin-only recording controls, and recording, security and reliability fixes.

### Added

- **Auto discover** in Settings → Cameras scans a subnet or address range (the server's own by default) plus the subnet of every configured camera, shows each plug-in Reolink camera with its model and name where ONVIF is on, and fills in the add-camera form. Battery cameras are still added by UID.
- **A camera that gets a new IP is followed.** Neolink.NET learns each camera's UID at login and, when the configured address stops answering, finds the camera by UID and connects there; **Use new address** writes it to config.json. A camera that stays down is looked for less and less often, up to once an hour.

### Changed

- **A relative recording `path` is taken from the config file's folder**, not the working directory (System32 for the Windows service). Footage already at the old location stays in use until you move it; the log names both folders.
- **Only the admin can reboot a camera, switch privacy mode or turn off its SD recording,** as with suspend: each stops recording.

### Security

- **The LAN-only first-run setup now holds through the web UI**, which used to reach the check as 127.0.0.1, and a page on another site can no longer create the admin through a LAN visitor's browser.
- **Sign-in protection counts each browser's own address**, so failed UI sign-ins no longer block everyone's sign-in.
- **The RTSP server refuses oversized requests, caps open connections at 512,** and closes clients that send nothing for 75 s while not playing over TCP.

### Fixed

- **Footage lengths come from the file itself,** so the timeline stays right across a daylight-saving change, and a new segment never overwrites one with the same name.
- **Retention only deletes folders Neolink wrote,** so dated folders of your own in a shared recording root survive.
- **A Windows path such as `E:/recordings` is called out on Linux:** the log names the folder it really means, and Settings → Storage refuses it, instead of it silently becoming a folder under the working directory.
- **Viewers that vanish are dropped:** RTSP and live-view connections that stop answering no longer hold a battery camera awake.
- **MQTT gives up on a broker that never answers the handshake** after 10 s, and reconnects within 2 s after a working session drops.

## 1.2.1

A host-network Home Assistant add-on for UDP-only battery cameras, faster camera walls and live view, and safer defaults for a server set up while exposed.

### Added

- **Neolink.NET (host network) Home Assistant add-on** for UDP-only battery cameras (Argus line, Solar Floodlight). Same image and version as the stable add-on; install it instead of, not beside, the stable one.
- **The add-ons refuse to start on a port another service holds** and say which, instead of crash-looping.

### Changed

- **Big camera walls come up faster:** tiles paint on the first frame and catch up at speed, stills are cached, and event previews wait until the tiles are live.
- **Live view runs closer to real time:** the cushion starts at 0.35 s instead of 1 s and only grows if the link stutters.

### Security

- **First-run admin setup only accepts LAN callers** (`ui.remote_setup` lifts that).
- **Sign-in protection is switched on by the first-run setup;** existing installs keep their setting.
- Responses carry `Referrer-Policy: same-origin` and `X-Content-Type-Options: nosniff`, so tokened media URLs never leak to other sites.

### Fixed

- **The AI connection test gives up on an unreachable LLM server after 10 s** and names the host and port.
- **Tiles no longer hang on "connecting…" after a camera's `stream` setting changes:** they switch to a stream the camera still serves.

## 1.2.0

Cameras without an HTTP API get their settings and SD-card playback over Baichuan, event search moves into a dialog and gets much smarter, and two new camera-side behaviours ship switched off.

### Added

- **Camera settings over Baichuan (beta):** SD recording on/off, automatic reboot, PTZ guard position and patrols, privacy masks, doorbell chimes (volume, light, silent mode) and smart-detection rule sensitivity, with no camera HTTP API needed.
- **Cameras without an HTTP API get picture sliders, speaker volume, PTZ presets and AI sensitivity** over Baichuan, in the panel and in Home Assistant.
- **SD-card playback for cameras without an HTTP API (beta),** such as the Lumus, over Baichuan.
- **Encrypted SD recordings** play after you enter the recording password in the SD view; the password is kept in memory only.
- **Object left / object taken events** from the camera's item rules record, notify and reach Home Assistant as their own opt-in event types.
- **Battery cameras: the seconds before Neolink connected (beta).** After each event, the camera's own recording is fetched from its SD card, kept beside Neolink's clip and played first; off by default, switched on under the camera's Recording tab.
- **Timeline: an SD card switch** plays that camera copy for the seconds before Neolink began recording; off by default and remembered per account, as Events only now is too.
- **Camera clocks can be corrected from the server** (Server settings, Recording tab, off by default): when on, a camera clock that drifts or loses its date is set as the camera connects, which matters for cameras with no backup clock or blocked NTP.
- **Reasoning effort for AI descriptions:** the AI settings can send reasoning_effort (none to high) to OpenAI-style servers, and "none" also switches thinking off on Ollama. Not sent by default, since servers that don't know the field reject the request.
- **Server settings say why config.json can't be written** (wrong owner or permissions, read-only mount, missing file) instead of silently disabling the camera editor.

### Changed

- **Advanced search replaces the search bar on the Events page:** a dialog takes the question plus a period and the camera, review and threat filters, pre-filled from the list (the last 24 hours when no dates are set). Only events in that period reach the AI model, so searches answer much faster; a wide period gets a warning.
- **Search understands more:** a one-letter typo of an event-type word reads as the word ("ars" finds cars), visitors, guests and strangers are people, and an inflected word matches its other forms ("arriving" finds "arrives"). With a model configured, every described event in the period is read with its camera, time and detection tags, so a person the camera tagged as motion is still found by its description.
- **Home Assistant gains entities on existing cameras:** Object left and Object taken sensors on every camera, and Volume, picture, PTZ preset and AI sensitivity controls on cameras without an HTTP API. Nothing is renamed or removed.

### Fixed

- **Floodlight brightness and auto mode on cameras that never showed them** (the Duo Floodlight, and spotlights without an HTTP API such as the Lumus): Neolink asked with a message id these firmwares don't have.
- **SD recordings load much faster:** they are fetched with the camera's uncapped Playback command instead of Download, which the camera caps at 1 MB/s. Clips the camera won't serve over HTTP (a Video Doorbell with RTMP off) come over Baichuan instead.
- **SD recordings the camera damaged while recording now play:** when the browser's decoder gives up on one, the server re-encodes it with the damage concealed, as VLC and the Reolink app do.
- **Timeline: an event clip cut short by a dropped stream ends where its video ends** instead of freezing on the last frame while the cursor moves on.
- **Events page on phones:** the Events/Live and Server/SD card switches no longer collapse out of the toolbar, and filter chips stay on one line.
- **Cameras that allow one connection at a time** (NVR-kit models): when the second stream's login is reset while the first streams, the log says so once and names the Stream setting to use, instead of an error every 15 s. Retries back off from 15 s to 5 min and happen at once when the other stream stops.
- **ONVIF fallback probes the port the camera reports** (its own port table) before the usual 8000 and 80, its failure line lists every port tried, and a camera that reports ONVIF off is told to enable it rather than to set an address.
- **Self-wake log lines are one short line;** the probe evidence behind them moved to debug level.

## 1.1.1

### Added

- **RTSP users in the web UI:** under **Server settings → Users**, the admin can add RTSP users, change their passwords and delete them. Passwords are never shown, and changes apply after a restart.
- **Limit a web account to chosen cameras:** **cameras…** beside a normal user picks the cameras that account may see. The others vanish from its live view, events, timeline and search, and the server refuses them, at once.

### Fixed

- **A camera idling on on-demand video that lost its connection** (reboot, Wi-Fi drop) reconnects within a minute, instead of answering every stream request with "stream not ready" until Neolink was restarted (#62).
- **Wake-hint trust survives a restart.** The trust window carries on from the last hint instead of dropping back to scan-only until the next one (thanks to @dragners, #63).
- **Day / night mode set over ONVIF** keeps showing the mode you applied, where the camera went on reporting the old one.
- **A non-Reolink camera's detection no longer sticks on** when its end was lost in a dropped ONVIF poll, recording back-to-back max-length events of nothing. A detection quiet for 2 minutes is re-asked of the camera, and the log says when the camera itself keeps reporting one.

## 1.1.0

### Added

- **Non-Reolink cameras get detections** over ONVIF (motion, and person, vehicle or animal where the camera classifies them), recorded, notified and sent to Home Assistant like a Reolink's. Nothing to configure.
- **Settings for non-Reolink cameras, over ONVIF:** identity, stream settings, picture and day/night, pan/tilt and presets, zoom, overlays and reboot, each shown only if the camera offers it. ONVIF is found on the stream URL's host and login (`onvif_address` overrides both), and **Test connection** reports whether it answered.
- **A detection zone on every camera:** written to the camera's own grid where its ONVIF runs cell motion detection, otherwise kept by Neolink, where it limits only the live object boxes. Reolink cameras with their own grid are unchanged.
- **Stills for cameras without a snapshot command**, from the camera's ONVIF snapshot or a frame of its video (needs ffmpeg). Reolink snapshots are unchanged.
- ONVIF requests are stamped in the camera's own clock, and the login is offered over HTTP authentication as well as WS-Security.
- **PTZ in Frigate for Reolink cameras without ONVIF** (pan/tilt, the camera's presets and zoom), switched on per camera under **External connection** in the camera editor: one shared port with a profile per camera (Frigate 0.18+), or a port of the camera's own for older Frigate. Frigate signs in as one of the RTSP users (thanks to @mzspicoli for the prototype).
- **See who is watching:** on the Monitor page, the admin can click the Viewers card to list each live viewer's camera and stream, RTSP or web, address, user and how long they've been watching.
- **A way in for cameras that hang up the moment Neolink says hello.** A few models, so far all of them cameras sold bundled with an NVR, accept the connection and then drop it before answering, so they never appear at all. The opening message has two parts that other Reolink software fills in differently, and which one a camera will accept is only discoverable by trying, so two new per-camera settings let you try them: `max_encryption` and `legacy_login`. Troubleshooting has a short table to work down, and the camera's Test button re-reads the file on every click so you can find the answer without restarting each time. Cameras that already work are completely untouched: the opening message is byte-for-byte what it was unless you set one of these yourself. If you find a combination that works, please report it with your model and firmware so it can become automatic.
- **Live object boxes (preview):** switched on under **Server settings → Experimental**, your browser outlines the people, vehicles and animals in view while you watch one camera, an event clip or a timeline monitor, keeping to the camera's detection zone. The detector downloads once to the server; the server itself never looks at your video.
- **AI event descriptions list what they saw:** each described event carries the objects the model noticed as chips, each one a search of its own, and search ranks them above the prose.

### Changed

- The Camera settings tab no longer disappears on cameras without controls; the Ports tab is Reolink-only.
- Generic RTSP cameras show their address on the settings panel's identity strip (never the login).
- **Existing generic cameras get Detection events switched on, once.** Turning it off afterwards sticks.
- **The wake-hint trust window is configurable** (`wake_hints.trust_hours`, thanks to @dragners, #57), also under **Server settings → General → Wake hints**. The default stays 2 hours; past 24 hours the UI warns that a broken hint source goes unnoticed for longer.
- **Router wake hints can reach the Home Assistant add-on** (experimental): `5140/udp` (syslog) and `8443/tcp` (push decoy) are declared, both off until you map a host port. The beta add-on still publishes no ports.
- **Flat icons for events and object boxes.** The coloured emoji on event rows, titles, thumbnails and type filters, the little standing figure, the red car, the paw, are replaced by plain line icons in the same style as the rest of the toolbar, so they look the same on every device and sit quietly beside the text. The live object boxes use the same icons: a figure for a person, a car, a truck, a bus, a bicycle, and a paw for any animal; anything less familiar keeps its word, and the confidence stays beside it.

### Fixed

- **A raw `#` or `?` in an RTSP password now works**, in the stream URL and the settings page alike.
- **An RTSP camera's live view no longer fails for good** when its first parameter set was bad (for example as its RTSP service starts): the video size now follows each new SPS, including after a resolution change.
- **Generic RTSP cameras recover on their own.** A camera that stops sending video, or never answers, is reconnected after 20 s instead of freezing until a restart, and a drop after a healthy stream retries at once instead of after the longest backoff.
- **More RTSP cameras stream correctly**, handling the connection quirks go2rtc (the engine Frigate uses) handles: cameras that pick their own interleaved channel, send LF-only replies, redirect, lack GET_PARAMETER, or send parameter sets and large frames unusually. A frame with a lost packet is dropped rather than shown damaged.
- **The timeline panel no longer collapses when no camera is selected.** It keeps its height and stays empty until you pick one.
- **The Monitor page no longer jumps.** The memory chart's legend could break onto a second line and back again as the figures ticked over, re-laying the whole page several times a second. The legend now keeps each item on one line and reserves room for the widest figure, so nothing shifts as values change.
- **The desktop app recovers from a frozen page by itself.** When the web page inside the window stopped responding, nothing brought it back: clicks, F5 and Reload all waited on the stuck page, and quitting and reopening the app was the only way out. The app now notices within about half a minute, restarts just the page and reloads it, with the window and notifications carrying on as they were.
- **The event player fits a short window.** On a browser window that was not tall enough, the bottom of the player, the play button, the seek bar and the Older/Newer buttons, sat below the edge of the screen. The video now shrinks to leave room for them.
- **One unusable camera no longer takes every other camera down with it.** A single entry Neolink could not make sense of used to stop the whole config from loading, so all your cameras went dark over one, and the only way back was to open the config file and edit it by hand. It now skips just that entry, names it in the log along with what is wrong, and starts everything else. Adding or editing a camera in the web UI is checked exactly as strictly as before, so a mistake is still caught while you are making it rather than quietly dropped at the next start.
- **The Home Assistant add-on repairs a setting it had no way to take back.** Turning a camera's UDP switch on without giving it a UID wrote something the Options page could not switch off again, and that one camera stopped the add-on for all of them. It is now cleared at start-up, with a line in the log telling you to add the UID if you want UDP.
- **A refused command no longer drops the camera's connection.** Some old OEM firmware (Reolink IPC_36S8M, sold as the Swann NVW-485CAM) answers a refusal by echoing the request back; that used to fault the link before video ever started.

## 1.0.9

### Added

- **Emergency mode (beta).** One switch for when something is actually happening. Arm it and every camera's detections go out through whichever channels you have set up, ignoring the per-camera notification switches and the cooldown that normally spaces alerts out. The cameras you pick sound their siren and turn their lights on the moment you arm it, and hold them until you switch it off. It lives under Server settings → Experimental, tells you exactly what is about to happen before it arms, and shows up in Home Assistant as an "Emergency mode" switch on the Neolink.NET Server device, so an automation or a dashboard button can arm it too. While it is armed the whole system is brought live: a camera you had suspended reconnects, one sitting in privacy mode starts seeing again, and battery cameras stop dozing (which uses their charge faster), all of it put back exactly as it was when you switch emergency mode off. The toolbar pulses red while it is armed and carries its own off switch. It only forwards detections from cameras that record events. Nothing is written to your cameras' own settings: switch it off and sirens stop and lights go back to how they were (after a server restart while armed, lights are switched off rather than restored, since the earlier state is no longer known).
- **Camera-offline alerts can carry what the camera last saw.** Turn it on under Notifications and the alert arrives with snapshots from the last detection before the camera stopped answering, so a cut feed still tells you what was there. Off by default, and you choose how many images and how recent that detection has to be.

### Changed

- **The event player fits a phone.** Playback speed and recording quality now share one row at every screen width, separated by a thin divider instead of the SPEED and QUALITY headings that pushed them onto two lines; the chips say what they are, and a tooltip names the group.
- **Search as you type.** The Search button under AI Search is gone: the box searches by itself a second after you stop typing, or the moment you press Enter, and Escape clears it. A single letter never fires a search. The BETA badge has come off, and on a phone the heading steps aside so the field gets the whole row.
- **Small tidy-ups.** The NEW badges on Detection zone, Notifications and Webhook settings have come off. The Events page stops polling while its browser tab is hidden and catches up the moment you look again.

### Fixed

- **A siren that could not be silenced no longer lets its camera doze.** When switching emergency mode off failed to reach a battery camera, the camera was allowed back to sleep with its siren still latched, where the retry could not reach it. It now stays awake until the siren is confirmed off.
- **Search fixes.** "before Tuesday" reaches all the way back instead of stopping 31 days earlier, and words with a hyphen or an apostrophe ("high-vis", "o'clock") find their matches.
- **The threat filter no longer hides events that have no AI rating**, so it cannot strand you on "No events match the threat filter." after AI descriptions are switched off.
- **A session that expires behind the sign-in screen now stops every live stream at once.** The server's refusal used to bring up the sign-in overlay while the cameras carried on streaming, and playing audio, underneath it, because a live stream is only checked when it connects. Signing in again reconnects them.
- **Sign-in return links are checked more strictly**, so a crafted link cannot bounce you to another site after signing in.
- **Translations.** The battery tile's "Watch now" and the zone editor's "Watch" had shared one translation, and the "NEW" badge was untranslated.
- **No more flash of empty tiles on a page refresh.** The home page used to paint a default grid of empty "+" tiles first and then snap to your saved layout once it had been read back. It now shows a small "Loading…" panel until the layout is known, then paints it once.
- **Event notifications no longer lose their snapshots when the clip has already finished.** A finished recording keeps its index at the end of the file, and the snapshot sampler fed the file to the decoder front to back, so the decoder never reached the index and gave up without a single frame. Those emails and webhooks then carried only the thumbnail. The sampler now hands the index over first, and snapshots come out of finished and still-recording clips alike, encrypted footage included.

## 1.0.8

### Changed

- **Live video and recordings do less work per frame.** The server used to copy every video frame two or three times before sending it to your browser or writing it to disk. Now it copies once. That removes about 99% of the memory churn per viewer, so a busy server stutters less. The video itself is byte-for-byte the same.
- **The events list answers 40× faster.** Every few seconds the events page asks the server what is new, and the server used to re-sort every event it had ever kept to answer. It now keeps them sorted and reads off the top. Same list, same order.
- **The home page sets itself up in one step instead of nine.** Each screen refresh used to make nine separate round trips to the browser; now it makes one. Most noticeable on phones and remote connections.
- The Docker image no longer installs time zone data itself, because the base image already includes it. Builds are quicker; time zones behave exactly as before.

## 1.0.7

### Added

- **Event notifications can sample their snapshots in memory.** A new snapshot-source option (Server settings → Notifications) taps the camera's live stream in RAM instead of reading the clip file while it is still being written, for setups whose storage makes mid-write reads unreliable (#52). Clip sampling stays the default; the tap is budgeted (48 MB per event, oldest footage dropped whole-GOP first) and every failure still falls back to the thumbnail, so the notification is never lost to it.
- **AutoPlay switch on the Events page.** Unchecked, selecting an event or opening an event link loads the clip paused until you press play. The choice is saved to your account and follows you across browsers; signed out, the browser remembers it.

### Changed

- **The event player marks a live event on its recording line**: an amber "recording…" chip replaces the banner that sat above the video. On phones, AI descriptions fold to one line behind "more…" (with "less" to refold), the AI description's BETA tag is gone, and a successful AI connection test shows its verdict in green.

### Fixed

- **Opening an event while it was still recording could randomly fail with "Playback failed" until you navigated away and back.** A browser streams a clip over several requests and resumes with a validator, but a growing file has no stable representation to validate against, and a mismatched resume is a fatal media error in the browser, not a retry. Still-growing clips are now served as one plain full stream with nothing to mismatch, the on-disk scan tolerates torn tails instead of degrading to an unplayable fallback, and the player quietly retries an ongoing clip for a few seconds rather than sticking on the error. Finished clips are byte-for-byte untouched: full seeking, hard caching.
- **Finished clips now play through Home Assistant ingress.** The ingress proxy mis-stitches ranged media, which broke clip playback in browsers while the same bytes downloaded fine. Clips behind ingress are served as one plain stream; direct, Docker and reverse-proxy access keep full range support.
- **The desktop app no longer strands you on the "Can't reach" screen after downloading a clip.** The download aborts its own page navigation, which the shell mistook for the server going away.

## 1.0.6

### Fixed

- **Playing an event while it was still recording could still fail intermittently.** Two causes. Encrypted clips: a reader could promise bytes the growing file's in-place resealed tail could not deliver, aborting the player mid-response and silently losing that event's email snapshots through the same read path; readers now serve exactly the decryptable prefix measured at open. All clips: responses now carry a validator (ETag), so a browser fetching a growing clip across several range requests restarts cleanly when the file grows instead of stitching two file states together and failing to decode.

## 1.0.5

### Added

- **AI Search on the Events page (beta).** Search in plain language, in all six UI languages. Structured queries (types, cameras, dates, times) answer instantly; descriptive ones ("someone in a red jacket") use the configured AI model and its stored event descriptions. Works best with AI event descriptions enabled; without a model, basic keyword search still works.
- **Download button in the event player.** Saves the full-quality clip as a file.
- **The Events page is live.** New events appear in the sidebar as they happen. An open event shows a clear "Still recording" banner and switches to the finished clip by itself when the event ends.
- **Camera and threat-level filters are multi-select** and persist per user profile. New cameras are included by default; a funnel icon shows when a filter is active. The Logs page gains a camera filter.
- Signing in from a deep link now returns to the page you asked for.

### Fixed

- **Playing an event while it was still recording could permanently break its playback in the browser**, while VLC played the file fine. The live index no longer points past what is on disk, clips reach the disk continuously, and an event only reports closed once its file is finalized.
- **A camera failing mid-recording now ends the clip cleanly at the gap** instead of gluing resumed footage onto it, which corrupted playback. The event itself continues and closes normally.
- **Recordings no longer lose their tail when event notifications sample the clip.** The snapshot decoder runs at low priority with capped threads so it cannot starve the camera connection feeding the recording.
- The SD preview player falls back to the HD clip automatically when the preview cannot play, and events whose capture never received a frame stop advertising a clip or preview.

## 1.0.4

### Added

- **Webhook notifications speak push now.** An event's `{message}` is the one line a phone notification wants, "Person on Driveway at 14:32", instead of the email's full story (which is still there: a new `{detail}` placeholder carries it, and JSON mode gains a `detail` field). Snapshots ride along exactly as before, and server alerts are untouched.
- **Notifications can link back to their event.** A new optional "Server address for links" field under Webhook settings tells the server the address you reach it at (behind Docker or a reverse proxy it cannot know this itself). Once set, every event notification carries a deep link that opens that event's clip in the web UI: ntfy opens it on tap (the native Click header, added automatically in snapshot mode, an explicit X-Click line still wins), JSON mode gains a `link` field, and the Discord, Gotify and Slack presets plus the default templates end with a `{link}` line, saved custom templates opt in by adding the placeholder. Leave the address blank and everything renders exactly as before.

### Fixed

- **A full notification queue is a real signal again.** The queue's drop mode reported success for alerts it silently discarded, so the "queue full" log could never fire, a dropped event email still burned that camera's cooldown window, and a dropped server alert went quiet for hours believing itself sent. Drops are now detected, logged, the cooldown is given back, and a dropped server alert retries on the next poll.
- **The Home Assistant notification switches stay in sync.** Flipping Email/Webhook events from the web UI or camera panel never re-published the HA switch state, so a presence automation could read yesterday's value indefinitely. Both the periodic refresh and the immediate change republish now carry the notification switches.
- **Snapshot-heavy notifications get the time they need to upload.** Email and webhook sends were bounded by fixed windows (25 and 15 seconds) that also covered uploading the body: fifty snapshots are megabytes of base64, undeliverable on a slow uplink inside any fixed window, and the cooldown was spent anyway. Both budgets now scale with attachment size, capped at ten minutes.
- **Webhook deliveries survive their own configuration.** A typo in a saved header name ("X Title:") threw on every send and killed the whole delivery, bad names are now skipped. A quote in a camera name broke every Discord/Slack/Gotify delivery (placeholder values are now JSON-escaped wherever the body is JSON). And `{time}` stays Gregorian on servers with Buddhist- or Hijri-calendar locales.
- **A wedged ffmpeg can no longer hang snapshot sampling forever.** The old 60-second kill sat after the read that stalls when storage does; the decode is now bounded by a 120-second cancellation that kills the process tree and keeps whatever frames arrived.
- **Changing the email delay mid-event no longer loses that event's notification.** The event-close hook now honors the decision made when the event started instead of re-reading the changed setting and assuming someone else sent it.
- **Notification dialog housekeeping.** An access token typed and then abandoned (dialog closed without saving) was silently saved along with the next unrelated Save: the field now resets when the dialog reopens, as do the green/red test verdicts, so a stale "Test failed" can't greet you hours later. Preset switches no longer discard half-typed header lines without a colon. And a camera whose Email/Webhook events switch is on after that channel was unconfigured now says plainly that nothing is being sent, instead of describing a healthy delivery.
- **Update checks got two corrections.** The no-releases tag fallback trusted GitHub's tag order, where lexically v1.9 outranks v1.10: it now picks the highest actual version. And the daily timer now shares the page-load nudge's one-check-in-flight gate.

## 1.0.3

### Added

- **Cameras can email their events, snapshots attached.** A per-camera switch (camera ⚙ → Recording → Email events) mails every detection event to the notification recipient: five seconds into the event by default, because an alert that waits out a four-minute visit arrives four minutes late. The delay is configurable (0 = send when the event ends and sample the whole clip); the recording keeps rolling either way, and the email says "still ongoing" when it is. Each mail carries 1–50 snapshots (default 3) sampled evenly across the event's own footage: the pre-roll that opens every clip is context for the recording, not the alert, so sampling starts at the detection and the subject is in frame instead of the empty scene before them. Encrypted footage samples the same as plain, and without ffmpeg the event's thumbnail goes instead, so the mail is never empty-handed. The camera's event-type chips already decide what gets recorded, so they decide what gets emailed: one filter, not two. The global knobs (snapshot count, send delay, a per-camera cooldown defaulting to 2 minutes so a busy driveway can't flood an inbox) sit with the rest of the mail setup under Server settings → Notifications, and the whole path rides the existing notifier: composition on its own task, the send on the bounded queue, a dead mail server never touching recording. An email that fails to compose or queue gives its cooldown window back: the next event in the window is then the recipient's only shot.
- **Webhook notifications: ntfy, Discord, Gotify, Slack, or anything with a URL.** A second notification channel next to email, built for broad compatibility: pick a preset, paste the URL, send a test. ntfy gets the snapshot as a real push attachment, Discord gets the images uploaded into the channel, Gotify and Slack get clean formatted messages, and the JSON preset sends the full event (camera, labels, time, duration, ongoing, snapshots as base64) for Node-RED, n8n, Home Assistant or your own script. Under Advanced the raw knobs are yours: method, body mode (JSON / text template / snapshot image / multipart), a template with placeholders ({title} {message} {camera} {labels} {time} {duration} {status} {server}), and extra headers, so a target nobody wrote a preset for is a template away. Works with or without email configured; per camera it is its own opt-in switch next to Email events, server alerts (storage, offline…) can ride along or not, and the send timing, snapshot count and cooldown are shared with event emails. Homelab TLS is a first-class citizen: an "Accept self-signed certificates" switch covers reverse proxies signed by an internal CA, and a failed test now reports the real reason (certificate, DNS, refusal) instead of "see inner exception". Protected endpoints get an Access token field: sent as Authorization: Bearer, stored encrypted at rest like the SMTP password and write-only to the API; a manual Authorization header line still wins for other schemes. Same isolation contract: a dead endpoint is a log line, never a recording problem.
- **The two notification worlds stopped sharing a name.** The per-device tab is now called Browser alerts (with its own icon), and each tab links to the other: pop-ups on this device live one tab over from the email and webhook channels the server sends on its own. The Notifications tab itself is regrouped into Email settings, Webhook settings, Event notification settings and Server alerts, with the per-camera offline overrides folded behind an advanced button instead of stretching the page by one row per camera.
- **The per-camera notification opt-ins are Home Assistant switches now.** Every recording camera's device grows "Email events" and "Webhook events" switches, the same stored settings as the camera panel toggles, so an automation can arm notifications when you leave and silence them when you are home, or run them on a schedule. Like the Detection events switch they stay controllable while the camera itself is offline or asleep, battery cameras included.
- **A "Send a test alert" button in the alerts panel.** Once permission is granted, one click pops a real notification through the exact path a detection uses, so "granted but nothing arrives" (OS focus modes, the browser muted in system notification settings) is diagnosable on the spot. In all seven languages.
- **Shrinking a retention window now asks first.** Retention judges existing footage on the next hourly cleanup pass, so typing 5 into a field that said 30 quietly erased ~25 days of history within the hour. The camera panel's three windows (event clips, continuous, archive) now confirm any reduction, spelling out what happens and when, and saying "moved to the archive" instead of "deleted" when archiving makes that the truth. Cancelling snaps the field back.
- **Retention now logs the window it is actually applying** (Debug, one line per camera per hourly pass): which day is the cutoff, and whether footage is being deleted or archived. "I shortened retention and nothing was deleted" was otherwise unanswerable: the number the running server uses never appeared anywhere.

### Fixed

- **Browser alerts over plain HTTP stop giving impossible advice.** Field report (Firefox, HTTP on a LAN address): the alerts panel said notifications were blocked and to re-allow them in the browser's site settings, but no permission popup ever appeared, and allowing them manually changed nothing. Notifications need a secure context, and the browsers disagree on how to say no: Chrome removes the API entirely on HTTP (which the panel detected), while Firefox keeps the API and silently auto-denies every request (which read as "blocked"). The panel now checks the secure context first, so Firefox-over-HTTP gets the honest answer, use HTTPS (a reverse proxy) or localhost, instead of a settings goose chase.
- **"3 snapshots" now means three, spread across the whole event.** Two ways the sampler under-delivered: the decode rate came from a duration estimate the clip on disk didn't have to match (a 68 s event asked for 3 and got 1), and a rate floor combined with a tight frame cap could stop the decode a few seconds in, so a long event's snapshots all came from its opening moments. The decode now over-produces at a rate honest to the event's length, with a cap wide enough to reach the end of any clip, and a clip that turns out far shorter than its event (recording started late, the disk hiccupped) is re-sampled at the length the first pass proved. Exactly the requested number is picked, evenly, first and last included. When fewer can be attached, both the log and the email say why instead of leaving a count that looks like a bug: no ffmpeg on this server (the single attachment is then the event's thumbnail), no saved clip for that event, or a clip with no more decodable frames. Installs without ffmpeg now say so at startup whether or not AI descriptions are configured.
- **Server settings uses the screen it is given.** The dialog was pinned to 700px tall, so a 1440p monitor scrolled through settings it had the room to show. It now grows to 90% of the viewport (capped at 1200px, where a dialog stops being easier to read), still fixed-height so switching tabs never resizes it, and measured in `dvh` so a phone's URL bar can't push the Save button off-screen.
- **Deleting more than 1000 events at once stopped failing, and stopped blaming your account.** The delete endpoint caps one request at 1000 ids, so selecting 1063 events came back 400; the events page turned every failed request into "are you signed in as an admin?", which sent people looking in the wrong place entirely. The page now sends large selections in batches of 500 and merges the summaries, and when a request really does fail it shows the server's own reason, including, if a batched delete is interrupted midway, how many events were already deleted.

## 1.0.2

### Added

- **The Windows installer can now set up a complete standalone system, no
  Docker, no Home Assistant.** The MSI gained a second, optional feature:
  "Local server (Windows service)". Tick it and the full Neolink.NET server
  installs beside the desktop app and runs as a Windows service: recording
  and serving your cameras around the clock, signed in or not, surviving
  reboots. Its config lives in `C:\ProgramData\Neolink.NET\` (written as a
  starter on first launch, recordings defaulting to a `recordings` folder
  there, both changeable in the web UI), its log rolls in `logs\` beside
  it, and the installer opens the Windows Firewall to the local subnet for
  the exe so phones and NVRs on the LAN can reach the web UI and RTSP.
  Leave the feature unticked and the installer behaves exactly as before: a
  desktop client for a server you already run. The web UI's Restart button
  works on the service too: a service cannot restart itself, so the
  installer configures Windows' own recovery actions and a UI-requested
  restart exits in the one way those actions answer, the same recovery
  also brings the service back from a real crash. The desktop app notices a
  local server install and prefills `http://localhost:8655` in its connect
  dialog, so the standalone first run is install → Connect. Uninstalling
  leaves `ProgramData` untouched: configs and footage are yours; a
  reinstall picks them straight back up.
- **`--service` and `--log <path>` server flags.** `--service` is the
  Windows service entry point (run from a console it says so and carries on
  as a normal console app); `--log` mirrors the log to a file that rolls to
  `.old` at 10 MB: how a service, which has no console, stays debuggable.
  Both work on any deployment, not just the installer's.
- **A one-command demo.** `docker run --rm -p 8655:8655
  ghcr.io/borexola/neolink.net:latest --demo` (or `neolink.net --demo` with
  ffmpeg on PATH) runs the whole product against four synthetic cameras:
  ffmpeg-drawn looping footage pumped through the real pipeline, detections
  pulsing on a timer, a seeded two-day event history, 24/7 recording to the
  timeline, no hardware, no config, and nothing saved (everything lives in
  a temp folder wiped at the next start). Built to be hosted as a public
  "try it" instance too: account creation is disabled in demo mode, which
  keeps the whole admin surface behind its existing "create the admin
  account first" gate, and the world resets itself with a clean exit every
  six hours, run it under a restart policy and every reset is a fresh
  world.

- **The desktop app keeps a server list.** Every server the app connects to
  is remembered (sign-in included, DPAPI-encrypted like the active one), and
  the tray's new "Servers, switch or remove" dialog moves between them with
  a double-click, a home and a remote instance stop being a retyping
  exercise. Removing one asks first and erases its saved sign-in from the PC
  only; removing the server you are connected to restarts into the connect
  dialog, like a fresh install. Until now there was no way to drop a server
  at all, only to overtype its address with another.

### Fixed

- **UDP cameras stop silently losing to Hyper-V on Windows hosts.** The
  client side of UDP discovery, wake probes and battery-camera connects,
  bound its local port by picking randomly inside the official client's
  53500–53999 band and giving up after a few misses. On Windows, Hyper-V and
  Docker reserve "excluded port ranges" in ~100-port blocks that can swallow
  nearly that whole band (438 of the 500 ports on the dev machine), and
  every miss was silent: wake probes reporting an awake camera as asleep,
  UDP connects dying before a single packet, intermittently, at whatever
  rate the exclusions dictated, shifting whenever Hyper-V restarted. The
  band was convention, not contract (the camera learns our port from the
  hello itself), so binding now falls back to the OS's ephemeral allocator,
  which dodges exclusions by design. Found because the UDP selftests flaked
  in the same waves; they now bind ephemeral mock ports, survive Windows'
  ICMP-reset quirk, and run their mocks on dedicated threads: twelve
  consecutive green runs on the machine that flaked.

- **Refreshing the page now counts as checking for updates.** The update
  banner's data came from a server-side check that ran at startup and then
  every 24 hours: a release landing just after the daily poll stayed
  invisible for a day, no matter how often the page was reloaded. A page
  load now pulls the next check forward, throttled to at most one GitHub
  call per six hours so an office full of tabs still spends one request.

- **The empty wall's hint caught up with the product.** With no cameras
  configured, the sidebar (and the server log) still said to edit
  config.json, from the era before the UI could do it. Both now point at
  Server settings (the gear icon): add the first camera there and restart
  when prompted. All seven languages updated.

- **The desktop app's dialogs no longer clip on scaled displays.** The
  connect and notification windows declared DPI scaling but, being built in
  code with no designer baseline, never actually scaled, on a 125% or 150%
  display the text grew into fixed pixel sizes and buttons fell off the
  bottom. Both now scale with the font from an explicit baseline, and the
  connect dialog got room for its longer first-run guidance.

## 1.0.1

### Fixed

- **Motion-config writes step down a ladder the camera chooses.** Field
  report from 1.0.0: on some models the motion-sensitivity slider and the
  detection zone save came back refused by the camera, "param error" on the
  Video Doorbell line, "err get data from json" on the Elite WiFi, while an
  RLC-810WA accepted the identical write. The cause is the round trip
  itself: Neolink writes the config back whole to preserve every sibling
  field (schedules, sens tables), and some firmwares answer GetMdAlarm but
  refuse their own object re-ingested, the app avoids this by writing a
  PARTIAL object. A rejected write now steps down: the full object first,
  then the app-style minimal object (channel plus only the changed section),
  then the legacy Alarm dialect revalidated against that object's own grid
  dimensions. Whichever rung the firmware accepts is remembered per camera,
  so later writes take it directly, and every step down is a log line: a
  camera that exhausts the ladder names what each dialect answered instead
  of leaving a bare rejection.

## 1.0.0

### Added

- **A dropped browser connection no longer takes the page with it.** The
  per-render JS wiring on the camera wall, eleven interop calls that
  re-attach the zoom, audio, drag-and-drop, Esc and event-strip helpers,
  ran unguarded. When the circuit went away mid-render (tab closed,
  navigation, a reconnect after a network blip) the cancelled call escaped
  the render lifecycle, which tears the circuit down for real: the page
  drops and anything unsaved on screen goes with it, which is how a
  detection zone being painted could vanish. Cancellations and
  disconnections are now absorbed there and in the zone editor; a genuine
  JavaScript fault still surfaces rather than being swallowed.

- **Detection-zone editor.** The camera dialog's detection-sensitivity
  section gains an Edit zone button: the camera's own watched/ignored cell
  grid, painted over its latest snapshot. Drag to paint the cells the camera
  should ignore, no motion or AI alarms fire there, in the Reolink app and
  in this server's event recording alike. Whether a drag blocks or watches
  is an explicit Block/Watch toggle above the grid, not a guess from the
  first cell under the pointer: on a fine grid you cannot see which cell a
  drag starts on, so inferring the direction from it (a beta round did) made
  every drag a coin toss. A drag marks a RECTANGLE, the way
  the camera's own app does, because shading cell by cell does not scale:
  a 4K camera reports a grid of some 23000 cells, so clearing a driveway
  would mean dragging across hundreds of them one at a time. Any shape is
  composed from a few boxes, and one drag now does what a long serpentine
  drag did before. The picture and grid lines are also rendered once into a
  cached layer rather than on every pointer move, and shaded runs go out as
  one rectangle per run instead of one per cell, so a dense grid stays
  responsive while dragging. Most cameras govern every detection type with ONE zone,
  and those get a single grid with a line saying so; a camera that really
  does keep a separate grid per type gets a chip per type. Which it is comes
  from what the camera reports a grid for, not from which types it can
  score, a different question that nearly every model answers "all of them"
  to, and the reason an earlier beta offered person/vehicle/animal tabs that
  could only ever say "no zone". The grid's dimensions are whatever the camera
  reports, and the write is refused rather than scrambled if they changed
  under a stale editor (firmware update mid-edit). Painting is entirely
  browser-side: the server sees one table string on save, and the
  surrounding config (schedules, sensitivities, target sizes) goes back to
  the camera untouched, same read-modify-write discipline as the
  sensitivity sliders. Exposed as GET/POST
  `/api/cameras/{name}/detectionzone` for scripting. Needs the camera's
  HTTP API, like the sensitivity sliders it sits beside; a camera that
  can't produce a frame still opens the editor: the grid works over a
  blank background labelled "no snapshot available". Firmwares that answer
  the newer motion-config command but keep the zone grid only in the
  legacy one (the Video Doorbell line, one grid there, shared by every
  detection type) are read and written through the legacy object; when a
  camera has a zone in the Reolink app but neither motion object carries a
  grid, the server logs the firmware's actual field names once so the
  missing dialect can be reported and added. In all six languages. Fixed
  during the first beta rounds: the snapshot behind the grid was requested
  from the server's own loopback address (the circuit's view of the server,
  not the browser's), so it only ever appeared when the browser ran on the
  server machine; and the editor could not tell "this camera has no zone"
  from "the camera could not be asked", reporting both as the former. A
  zone read is a live camera round trip, so one slow answer armed the 60s
  transport backoff and a grid that was on screen a moment earlier came
  back as a camera without zones: the trap the HTTP feature sweep already
  keeps a cache against. Zones are now cached per type and stand in while
  the camera cannot be reached, the answer says which of the two it is
  (with a Try again button), a type the camera already rejected is no
  longer re-asked, and the firmware dialect is remembered so a doorbell
  costs one round trip per read instead of two. Two things could arm that
  backoff in the first place and are now fixed at the source: the
  speculative look for a zone in the legacy config object, which only runs
  after the camera has already answered, so it proves nothing about
  reachability, can no longer arm it by stalling, and opening the editor
  is treated as the explicit user action it is, so an armed backoff is
  bypassed rather than silently answering "nothing". A battery camera
  parked asleep still gets radio silence; forcing packets at one would fake
  a wake edge for the scanner. The editor is also bigger, because the cell
  COUNT is the camera's (commonly 80x60) and how big one is on screen is
  therefore the only thing that decides whether painting is a chore: the
  first beta left cells about ten pixels across, now around fourteen. The
  grid is fitted to the space available rather than overflowing it, so the
  whole frame stays in view instead of needing a scroll mid-paint. The
  dialog keeps a fixed size from the moment it opens, the way the camera dialog it comes
  from does: a type the camera reports no grid for used to collapse it to
  a strip, so switching types resized it under the pointer.
  Beta note: the grid is written the way the API documents
  it ('1' = watched, '0' = ignored), before trusting an edit, open the
  editor on a camera that has a zone painted in the Reolink app and
  confirm the shading matches the app's; a firmware that inverted the
  convention would mean a saved zone ignores the wrong cells.

- **Sign-in protection (opt-in).** Switched on from the server settings
  Users tab, it locks an account after a configurable number of failed
  sign-ins (default 10) and blocks an address that keeps failing across
  accounts: the password-spraying shape, where no single account trips its
  own limit. Locked-out callers get one generic answer whether the account
  exists or not (no username oracle), the lock is checked before the
  password so a locked-out attacker costs no hashing, and every lock and
  block is logged with its source address for fail2ban-style tooling. It
  stays OFF until you ask for it: refusing a valid password is not something
  an upgrade should start doing by itself. The Users tab section shows live
  lockouts with an "unlock everything now" button, and a server restart also
  clears every lock: the break-glass way back in. Behind
  a reverse proxy (Home Assistant ingress, nginx, Caddy) the real client
  address is read from the forwarded-for header the proxy adds, so one
  person's failures never block everyone sharing that proxy; the header is
  believed only from a local/private peer, and only its last hop, the one
  the proxy itself vouched for, so a caller cannot mint a fresh address by
  sending the header themselves. A submitted username is neutralised and
  length-capped before it reaches the log or the tracking maps: a newline in
  a username could otherwise forge a whole "address blocked" audit line and
  aim fail2ban-style tooling at any address the attacker named, and an
  unbounded name could pin memory per attempt. Alongside it, the sign-in timing
  equalizer was corrected: an unknown username used to cost two PBKDF2
  passes against a real account's one, a statistical signature that kept
  usernames enumerable by timing. Both now cost exactly one pass, against
  a precomputed hash that belongs to nobody.

- **Esc closes the event playback dialog.** It routes through the dialog's
  own ✕, so closing by key and by click do exactly the same thing: the
  event is marked reviewed either way. In passing, the Esc handler now finds
  a dialog's close button by a stable marker instead of its localized
  tooltip text, which repairs Esc on the camera quick view for the five
  non-English languages (it silently did nothing there).

- **Recording can be switched on from the server settings.** A server whose
  `config.json` has no `recording` section, the state anyone gets by
  starting from the example config, where it is commented out, had no way
  to enable it short of editing the file, because the Recording tab was
  hidden precisely when it was needed. The tab is now always there: with no
  section it asks for a storage path and offers **Enable recording**, and
  with one it gains a **Disable recording** button that removes the section
  again. Presence of the section stays the only on/off signal, so nothing
  about existing installs changes and the file round-trips exactly. Enabling
  writes only the path, every other setting keeps its default, and the
  path is checked for writability before it is saved, rather than failing
  silently at the next start.

### Changed

- **Pressing Enter on the sign-in screen signs in.** It previously worked
  only from the password field, and even there it could submit the value
  from before the last keystroke, because the fields committed on change
  while the key handler ran first. Both fields now update as you type, both
  accept Enter, and a held key can no longer spend several sign-in attempts.
- **A tile whose codec this browser cannot decode falls back to the sub
  stream** instead of stopping with a codec string on it. H.265 needs a
  hardware decoder, and Chromium browsers refuse it outright when graphics
  acceleration is unavailable, a blocklisted GPU driver is enough, while
  Firefox on the same machine plays it in software. The tile now switches to
  the camera's sub stream and says why. The fallback is per-device and never
  saved to the layout, so other browsers on the account keep the main stream.
- **Recording and playback got cheaper.** Four hot paths found in the same
  review. Splitting an Annex-B frame into its units, which runs over the
  whole payload of every frame that gets recorded, searched byte by byte
  where the platform offers a vectorised search; the fan-out to viewers
  allocated on every media packet; serving a recording made before the
  indexed format seeked the file on every read, throwing away its read-ahead
  each time, and went through a thread hop for want of a real async read;
  and walking such a file's fragments allocated an array and a string per
  fragment, tens of thousands of them. The visible effects are lower CPU per
  recording camera, quicker timeline scrubbing over older footage
  (especially on spinning disks and across a network) and faster exports.
- **The sidebar's battery-camera badge dropped its BETA.** Baichuan-over-UDP
  has carried the Argus family through enough releases to stop apologising;
  the compact UDP pill stays so the transport is still visible at a glance.
  The camera panel's PORTS/transport details are unchanged.

### Fixed

- **A camera link could carry script into the web UI.** Opening
  `/cameras/{name}` for a camera the server does not have shows a notice
  naming it, and that notice rendered the name as markup. A link crafted to
  put a tag in the name therefore ran script in the browser of whoever
  clicked it, on the app's own origin, alongside a signed-in session. The
  name is escaped now. Every other place the UI renders markup was checked;
  all of them are fixed wording from the translation catalogues, never
  anything a camera, a URL or an event can influence.
- **An unreadable `users.json` no longer turns authentication off.** A file
  that could not be parsed, a truncated write, a bad hand-edit, a damaged
  disk, left the account list empty, and an empty list is exactly what a
  fresh install looks like, so the server dropped the sign-in gate and
  served everything to anyone. It now refuses sign-ins and says so, and it
  no longer rewrites the file it could not read, so whatever is in there
  survives for you to repair. Removing the file still starts first-run setup.
- **Visiting a camera no longer takes a tile off another one.** Opening a
  camera that is not on the wall has to put it somewhere; with the wall full
  it used the last tile, and the camera that lived there was simply gone:
  Restore view brought back the stream it had switched, never the camera
  it had replaced. A tile is now borrowed rather than taken: whatever it
  held is remembered and put back when the detour ends, including across a
  chain of camera-to-camera visits, and a page reload mid-visit comes back
  to the wall you arranged. A tile you reassign by hand while maximized is
  yours and is left alone.
- **The server log cannot be forged through camera or sign-in text.** Text
  that arrives from outside, a camera's XML, a submitted username, an event
  description, reached the log unescaped, so a newline in any of it could
  write a whole line of the attacker's choosing, including the "address
  blocked" line users are told to point fail2ban at. Control characters are
  now neutralised centrally, for every message rather than one call site at
  a time; multi-line entries such as stack traces keep their shape, indented,
  so nothing untrusted can begin a line.
- **A UDP battery-camera session only accepts its own camera's packets.**
  The socket took datagrams from anyone who found the port, so another
  device on the network could inject into the video stream or grow the
  reordering buffer until the server ran out of memory. Sessions are pinned
  to the camera's address (never its port, the Argus family answers from
  several), the buffer is bounded, and a rejected source is named in the log
  once rather than dropped in silence.
- **H.265 cameras wait for the parameter set that makes them playable.** The
  readiness check had two identical branches where one was meant to require
  the video parameter set, so an HEVC stream could be declared ready without
  it and produce a decoder configuration browsers reject. Streams and
  recordings now wait for it.
- **Desktop app: only web links go to the system browser.** A link the app
  declined to open in its own window was handed to Windows whatever its
  scheme, so a page could name a local file or a handler protocol and have
  the shell start it. Only `http` and `https` are passed on now.
- **A snapshot cannot be asked to serve arbitrarily old footage.** The
  freshness and staleness windows took any value from the URL, which put
  back the very "hours-old scene on a dashboard tile" the bounded fallback
  exists to prevent. Both are capped at an hour.
- Smaller ones from the same review: an email address is refused if it
  carries the characters that would inject an SMTP command or a mail header;
  the secret key and `users.json` are made owner-only while still empty
  rather than a moment after they are written; the ffmpeg capability probe
  no longer risks hanging on a build with a lot to say; a combined-MP4
  export cannot divide by a missing audio rate; the forwarded-for header is
  read strictly as its last hop rather than scanning back into entries a
  caller could have written; and two camera names that differ only in
  punctuation now warn at startup instead of silently sharing one Home
  Assistant device and one recordings folder.

- **Desktop app: clicking a notification no longer also opens the browser.**
  The 0.9.9 protocol toasts deliver a click to a running app twice, Windows
  performs the protocol launch, and the in-process click event fires too.
  That second path reported the toast's raw `neolink-desktop:` launch string
  as if it were an in-app path; glued onto the server origin it made an
  off-origin URL, and the origin guard did exactly what it is for and sent
  it to the system browser. The click now reduces to its in-app path before
  navigation, the duplicate delivery is recognised and ignored (each leg
  still works alone if the other breaks), and the selftest pins the
  reduction down so the raw form can never reach navigation again.

## 0.9.9

### Added

- **Event footage over HTTP with RTSP credentials.** An event's thumbnail,
  preview and clip (`/api/events/{id}/thumb` `/preview` `/clip`) now accept
  the RTSP user credentials over HTTP Basic, exactly like the snapshot
  endpoint always has: they are footage, so the footage rules apply,
  per-camera `permitted` lists included. The concrete win: a Home Assistant
  notification can attach the exact thumbnail of the event that fired it
  (the event id rides the MQTT "Last event" payload) using the credentials
  HA already holds, with no web-session token to mint or renew. The JSON
  endpoints (`/api/events`, `/api/cameras`, …) are metadata, not footage,
  and stay web-account only.
- **Desktop app: live video pauses while the window is hidden.** A tray app
  spends most of its life minimised, and until now the hidden page kept
  every camera streaming and decoding for nobody. A new tray-menu setting,
  **Pause video when hidden** (on by default), makes the live players drop
  their connections the moment the window hides, to the tray or minimised,
  and reconnect instantly on show. Notifications are untouched: the shell
  watches for events itself, outside the page. Needs a server on this
  version or later; against an older server the shell simply behaves as
  before.
- **Timeline: "Events only" playback (beta).** A new toolbar toggle for days
  with hours of nothing between the moments that matter: playback hops from
  event to event, from wherever the cursor stands it jumps to the next
  event, plays through it, and skips the quiet stretch to the one after,
  and pauses after the day's last event (pressing Play there starts the reel
  over from the first). It follows the EVENTS filter, so hiding a category
  skips its events too, and back-to-back detections play as one stretch
  instead of stuttering through sub-second hops. Off by default and per-visit
  while it proves itself; the classic continuous play-through, the right
  tool for 24/7 recordings, is untouched.

### Changed

- **The translated READMEs moved to `docs/translations/`**: six language
  files were cluttering the repository root; only the English README (the
  authoritative one) stays there. All cross-links updated.

### Fixed

- **A battery camera's wake event no longer claims footage from before the
  wake.** Events were stamped `start - pre_seconds` unconditionally, but the
  pre-roll is cut from a buffer of the live stream, and a sleeping camera's
  stream begins at the wake, so there was nothing to reach back into: the
  event tile promised a start half a minute before the clip's first frame
  and counted the fiction into the duration, reading as "missing" video
  (reported live from a Video Doorbell, whose complete SD copy made the gap
  obvious). The stored start now reaches back only as far as the footage the
  pre-roll actually holds; cameras that stream continuously are unaffected:
  their buffer always spans the full `pre_seconds`.
- **Desktop app: switching keyboard layout no longer crashes it.** The shell
  shipped with the server's globalization-invariant build flag, and WinForms
  resolves a real culture on every input-language switch, under invariant
  mode that lookup throws inside the window procedure and takes the whole app
  down (seen live with an English (Canada) layout, LCID 0x1009). The flag is
  gone from the desktop build; formatting stays byte-identical because the
  thread cultures are pinned to invariant at startup instead, and the desktop
  selftest now trips if the flag ever returns.
- **Desktop app: a black window now recovers by itself.** Three silent
  failure modes each left "web content gone, window still up" with no way
  back but a manual reload. A page load that fails mid-session, a reload
  racing a server restart, showed nothing at all, because the can't-reach
  screen only ever appeared before the first successful load; it now appears
  for every failed load, Retry button included. A WebView that navigated
  while hidden in the tray can come back with a live page behind an
  unpainted surface; every show now nudges the compositor and, if the
  document is genuinely empty, reloads it fresh. And a WebView2 process
  death now reloads the page, or cleanly restarts the shell when the
  browser process itself died, instead of leaving a dead window that looks
  alive. Underneath them all: hiding to the tray and showing again no longer
  toggles the taskbar-button style, which silently recreated the window
  handle every cycle, the one operation WebView2's composition survives
  worst, and the likeliest source of the black windows in the first place
  (a hidden window has no taskbar button; the toggle bought nothing). Each
  recovery and every hide/show now writes a timed line to desktop.log, so
  any future black window names its own cause.
- **Desktop app: notifications clicked in the Action Center now open the
  app on their event.** A missed toast slides into the sidebar, and clicks
  there never reached the app, an unpackaged app's in-process click event
  only works while the banner is on screen. Toasts now activate through a
  per-user `neolink-desktop:` link protocol (registered and kept repaired
  automatically), so a click works from the banner, from the Action Center
  hours later, and even when the app has quit meanwhile, Windows launches
  it and it opens straight on the event. The protocol accepts nothing but
  in-app paths; anything else lands on the dashboard.
- **A footage file smaller than 8 bytes no longer serves as a 500.** The
  footage vault sniffs every file's first 8 bytes for the encryption magic;
  on a shorter file that read stops at EOF and left the file position there,
  so the HTTP response announced the full length, wrote zero bytes, and
  Kestrel turned the mismatch into an empty 500. Found by the new selftest's
  4-byte thumbnail; real artifacts are never that small, which is why nobody
  hit it. The position is pinned back to the start after the sniff.

## 0.9.8

### Added

- **The web UI speaks seven languages.** Every label, notice, warning, tooltip
  and error in the UI now goes through a translation layer, and complete
  catalogues for **French, German, Spanish, Dutch, Polish and Portuguese** ship
  embedded in the app: pick one and the whole UI follows instantly, live: no
  container restart, no page reload, not even a reconnect. Spelled-out dates
  (day and month names) follow too, without touching the server's
  invariant-globalization build. All languages beyond English are AI-translated
  and cannot be fully verified for accuracy (the Language tab says so):
  corrections are welcome; the catalogues are plain JSON. Condensed translated
  READMEs (`README.fr.md`, `README.de.md`, `README.es.md`, `README.nl.md`,
  `README.pl.md`, `README.pt.md`) link from the main README, which remains the
  authoritative English documentation.

  The language is chosen where it is first needed: the initial "Secure this
  server" dialog asks alongside the admin username and password (and applies to
  the form the moment it is picked, so the rest of it reads in the language
  just chosen), and afterwards it lives under **Server settings → Language**:
  a tab every account gets, not just the admin. A signed-in user's choice is
  saved to their account (`users.json`) and follows them to other browsers; the
  admin separately sets the **server default**, which is what the sign-in
  screen and never-chose accounts use. A cookie carries the choice into the
  very first frame of the next page load, so a French user never sees an
  English flash, including the reconnect overlay, which renders before any
  live circuit exists. `ui.language` in `config.json` can seed the default for
  provisioned deploys; once anyone picks in the UI, the stored choice wins.

  English is the source language and needs no catalogue; a language whose
  catalogue is missing a string falls back to the English original rather than
  a placeholder, so partial translations degrade gracefully. Adding another
  language is one embedded JSON file plus one line in the language list.

- **Neolink.NET Desktop for Windows (BETA): an MSI-installed app that is
  there when you are not looking.** The same web UI in its own window, in the
  system tray, starting with Windows. It is a client: the server keeps running
  wherever it already runs, and because the window renders the live UI, every
  feature the server ships appears in it the same day with no separate app
  update.

  What it adds over the installable PWA is alerting that does not depend on a
  page being open. The web UI raises its notifications from a poll on its
  dashboard; navigate away and they stop, close the tab and they stop, and over
  plain `http` on a LAN the browser will not raise them at all (the
  `Notification` API needs a secure context). The desktop app runs its own
  alert connection with the same rules, so detections, camera outages and
  server problems arrive as real Windows toasts, with the event thumbnail, in
  the Action Center, clicking through to the clip, whatever the window is
  showing and whether or not it is open.

  Notification rules stay in one place: which cameras alert and for which
  detections, the per-camera offline alerts, the server-condition alerts and
  the cooldown are read from and written back to the **account** (the same
  `/api/me/settings/notifications` the web UI's alert panel edits), so a change
  made in either client shows up in the other. Quiet hours (with a separate
  choice about whether they may also silence faults), sound, thumbnails and
  poll cadence belong to the machine. `--test-notification` proves the path and
  says whether Windows accepted the toast, for when the answer is Focus assist
  rather than Neolink.

  The password is stored encrypted with the Windows account (DPAPI), a
  self-signed LAN certificate is an explicit opt-in that says what it costs,
  and "start with Windows" is a per-user Run entry, no administrator rights,
  no scheduled task, rewritten each launch so an upgrade that moves the
  executable cannot orphan it. Installing a newer build over an older one
  replaces it (no second entry in Add/Remove Programs) and shuts the running
  copy down first, which matters for an app that starts with Windows and is
  therefore almost always running during its own upgrade. Settings in
  `%APPDATA%\Neolink.NET\` survive both upgrade and uninstall. See
  [docs/desktop-app.md](docs/desktop-app.md).

- **Opus audio for RTSP clients, chosen per client, by URL.** Any camera URL
  takes an audio query parameter (`rtsp://host:8654/driveway?audio=opus`,
  `.../driveway/subStream?audio=opus`, …): `opus` carries the camera's
  AAC/ADPCM transcoded to Opus, what WebRTC ecosystems (go2rtc, browsers,
  Home Assistant WebRTC cards) take natively, saving them their own ffmpeg
  hop, `original` forces the camera's own track, so an NVR records AAC and a
  WebRTC gateway pulls Opus from the same camera at the same time.
  `"audio_transcode": "opus"` on a camera flips its bare URL's default. The
  transcode rides the same optional ffmpeg the AI features use (libopus,
  which the standard builds all carry), runs only while an Opus client is
  actually connected, and costs well under 1% of a core; without ffmpeg,
  and for any unsupported format, the request 404s with a log line saying
  why. Recordings, the web UI player and two-way talk always keep the
  camera's original audio.
- **AUDIO section in camera settings.** The speaker-volume section grows into
  the camera's own audio settings, offered per what each model exposes: a
  **record audio** switch (the camera-side flag that puts the microphone into
  every stream and recording, here, on the SD card and in the Reolink app
  alike), the speaker volume as before, and talk-and-reply / visitor volumes
  on models that have them (doorbells). Staged and applied like every other
  camera setting, always read from the camera itself. The record-audio switch
  is also announced to Home Assistant (per camera, only where the firmware
  exposes it) so automations can mute or unmute recordings.

- **PORTS tab: the camera's own service switches, live.** Each camera's
  settings dialog gains a Ports tab (admins only, in the UI and at the API)
  showing what the camera itself reports, Baichuan, HTTP, HTTPS, RTSP, RTMP,
  ONVIF, each with its port and on/off state, queried from the camera on
  every visit (Baichuan msg 37), never a saved value. Services can be enabled
  AND disabled right there (msg 36, the same switch as the Reolink app's Port
  Settings screen), each behind an explicit confirm that names what stops
  working; the Baichuan port (9000) can never be touched, it carries the
  very connection, and the result shown is always a fresh re-read of what
  the camera now actually reports. On connect,
  Neolink also audits the table once and says when a disabled service limits
  what it can do for that camera: HTTP off means no picture settings, no
  scaled AI snapshots (dual-lens models then answer the fallback snap with
  multi-megabyte panoramas) and no firmware checks; a camera with HTTP on
  but no `http_address` configured gets a hint to add one.
- **Sound on the timeline.** Recorded footage now plays its audio. Each monitor
  has a speaker button; because a wall of cameras playing at once would be a wall
  of noise, audio is *solo*: unmuting one monitor mutes the others, and tiles
  still start muted so they keep autoplaying. Follows the footage under the
  cursor, continuous recordings and event clips alike.
- **Timeline bookmarks.** Save a named stretch of a day's footage, "My son's
  first walk", 10:00–10:08, from the new Bookmark panel (toolbar button, or
  press B): the range prefills from the zoomed view or the cursor, exactly like
  Export. Saved moments draw as gold ribbons on the timeline and on the day
  overview; click one (or its row in the panel, which lists every saved moment
  across days) to jump straight there. Stored in a `bookmarks.json` next to the
  recordings so they travel with the footage, shared by everyone on the server,
  no database, as ever. Scrubbing, zooming and panning are untouched.
- **Threat-level filter on the Events page.** The point of the AI threat level
  is "show me what matters": a new filter (any / yellow + red / green / yellow /
  red) next to the camera filter cuts the list down to just the flagged events.
  It only appears once described events actually exist, so setups without AI
  descriptions see nothing new.
- **Fixed-rate AI frame sampling.** A second way to feed the model, alongside
  the frame budget: pick a rhythm, one frame every N seconds, and it holds
  for the whole event, so longer events send more frames and detail scales
  with duration (1 = a frame every second, 5–10 for long slow scenes). The
  budget mode stays the default; both keep the event's first five seconds at
  one frame per second, and a 600-frame safety valve keeps a pathological
  event from swallowing memory.
- **Keep sent AI frames on disk.** An opt-in switch (Settings → AI) that
  stores the exact JPEGs sent to the model in the event's folder
  (`ai-frames/`, each named with its time offset) so "what did it actually
  see?" has an answer you can open. Plain unencrypted files by design, even
  when footage encryption is on; they are written before the model call (so
  a failed description still leaves its evidence) and deleted with the event.

### Changed

- **Baichuan-over-UDP connect is no longer "experimental".** The Cameras
  editor's Connect over UDP field, the config example and the code drop the
  experimental wording: the transport has carried real battery cameras
  (including two-stage-sleep Argus models) through daily use.
- **Detection sensitivity and infrared brightness are out of beta.** The
  camera panel's sensitivity sliders (motion 1-50, per-AI-type 0-100) and the
  IR brightness control lose their beta labels, as do the matching Home
  Assistant number entities in the docs: entity ids and names are unchanged,
  so nothing moves in HA.
- **The Cameras editor is out of beta.** The server-settings Cameras tab
  (add/edit/delete with live validation, Test connection, write-only
  passwords) loses its beta label: it has been the routine way cameras get
  configured for several releases.
- **Footage encryption at rest is out of beta.** `recording.encrypt` and the
  Encrypt footage toggle lose their beta label: the format (chunked
  AES-256-GCM with sniffed reads, so plaintext and encrypted footage coexist
  forever) has been stable since it shipped, and nothing about the switch,
  the key handling or the threat model changes with the promotion.
- **AI event descriptions are now BETA.** The EXPERIMENTAL labels come off:
  the feature has proven itself end-to-end (llama.cpp, Ollama, LM Studio, and
  the Anthropic Messages shape) and is safe to leave on; feedback stays very
  welcome. Promotion came with a review pass:
  - **Test LLM connection now proves vision.** The test attaches a small
    embedded image, exercising the same request path real events use: a
    text-only model now fails at the Test button with a message that says
    exactly that ("rejected it once an image was attached"), instead of
    failing on your first real event.
  - **A transient connection failure no longer loses the description.** If the
    LLM server is unreachable when an event completes (restarting, swapping
    models), the job retries once after 10 seconds. Slow answers are still not
    retried: doubling the wait on a struggling model helps nobody.
  - **The default instruction no longer claims frames are "one second apart"**:
    sampling has spread frames across the whole event since the budget system
    landed, and the stated per-frame time offsets now agree with the prompt.
  - **Grounded narration.** Seen live: a person who walked away and never
    returned was described as "turning to walk back toward the house", the
    model completing a familiar story rather than reading the frames. Each
    image now travels with its own inline label ("Frame 3 of 12, +4s into
    the event:") right before it, so its timing cannot detach from the
    picture (on Ollama's flat-array API the labels join the text as a
    numbered list instead), and firm grounding rules ride every event
    request: state movement only when consecutive frames show it, say "left
    the view" instead of inventing a return, and trust the camera's own
    burned-in timestamp when one is visible.
  - **Very long events are described in parts.** Past 100 frames (a
    half-hour clip at a fixed rate) the frames go to the model in ordered
    windows of up to 100, each told what the previous part already saw so
    the narration continues instead of restarting; the answers append to
    the same event and the threat level is the most severe any part
    reported. A later part failing keeps what the earlier parts said.
  - **The frame budget's ceiling (20) is gone.** Set as many frames as you
    like: an event can only ever yield about one frame per second of its
    length, so a big budget simply means every captured frame is sent with
    none thinned away, the event's own duration is the natural limit. An
    invalid value (below 1) now turns the field red and disables save,
    instead of being silently clamped back on save ("it just reverts").
  - **Fast subjects are caught more often.** The event's first five seconds
    get one frame per second, and those frames are protected, however long
    the event runs, thinning only ever touches the later frames, so the
    moment that triggered the event stays at full density: a car passing at
    detection is often gone within seconds, and (snapshots being live-only)
    the clip's pre-roll can never be re-sampled, making the opening seconds
    the one chance to still see it. A snapshot the camera fails to answer is
    just that second's missing frame: the remaining slots proceed
    regardless. The "describing event" log line now also reports coverage
    ("12 frames over 14s of the 15s event"), so a puzzling description can
    be checked against what the model was actually shown.

### Fixed

- **Two-way talk that "works" but says nothing is now diagnosable, and
  fixable in the UI.** Talk always captured from the system-default
  microphone, and when Windows' default is not a real microphone (a headset
  amplifier with nothing plugged in, a virtual cable), the session went
  fully live and streamed perfect silence, TALKING on screen, nothing from
  the camera, no error anywhere. This hit the desktop app hardest: browsers
  let you pick a microphone in their permission prompt, the WebView2 shell
  has no such picker and always got the default. Three changes close it out:
  a **microphone picker** under *Server settings → Connection* (per device,
  stored in the browser/app, never on the account, hardware is not an
  account trait), with a stale choice falling back to the default rather
  than failing the call; a **silence warning**: when the first seconds of a
  live talk session carry no signal at all, a toast names the silent device
  and points at the picker; and a **refused handshake now reports itself**
  ("the talk connection was refused", with the close code) instead of the
  mic button silently snapping back to idle.
- **The desktop app recovers from "Session expired" by itself.** That overlay
  is not the sign-in expiring (tokens last 30 days): it appears when the
  page's live connection is gone for good: the server restarted, or the PC
  slept past the connection's retention. A browser user clicks *Reload*;
  nobody is at a tray app that started on boot, so the desktop shell now
  detects the state and reloads the page the moment the server answers again.
  Alerts were never affected either way: the desktop app's alert engine polls
  the server on its own connection, independent of the window, and signs
  itself back in silently. The overlay's wording is fixed with it: it now says
  *"Reload needed, the connection was away too long or the server restarted.
  Reloading signs you right back in."* instead of blaming a restart that may
  never have happened.
- **The desktop MSI's SmartScreen warning is explained rather than left to
  guess.** The installer is not code-signed, so Windows shows *"Windows
  protected your PC"* and then a UAC prompt reading *Publisher: Unknown*. The
  README and the desktop guide now say so plainly, give the two-click way
  through (**More info** → **Run anyway**), and mention `Unblock-File` for
  anyone who prefers clearing the download mark first.
- **HA add-on: a camera whose name is a substring of another's is added, not
  swallowed.** The launcher's "is this camera already in config.json?" test
  used jq's `inside()`, which compares strings by SUBSTRING, so adding a
  camera called `Drive` in the add-on options while `Driveway` existed counted
  as "already present", and the new camera silently never appeared. The test
  is now an exact (case-insensitive) name match, with a launcher test for it.
- **HA add-on: the Options page stops looking like the camera list.** Its
  `cameras` field only ever held six of a camera's settings, so a camera added
  in the web UI showed up nowhere on that page, an empty list beside two
  working cameras read as lost configuration. It is now documented as what it
  is (a head start for a new install, never a mirror of the web UI's list),
  the add-on log names which list is in play at every start, and the fields
  that were missing are there: `stream`, `uid`, `udp`,
  `wake_capture`, `keep_alive_hours` and `http_address`, enough to bring up
  a UDP battery camera without opening the web UI at all. Only fields you
  actually set are applied, so blanks and untouched toggles never overwrite
  what the web UI holds.
- **HA add-on: camera settings edited in the web UI survive restarts.** With
  cameras listed in the add-on options, every start REPLACED the whole camera
  list with the options' six fields, so anything the Cameras editor saved
  (UID, wake capture, UDP transport, streams, HTTP address) was silently wiped
  on the next boot, and an empty options password could clobber a stored one.
  The launcher now merges per camera: the options' own fields still win, every
  other field survives, an empty options password keeps the stored one, and
  cameras added in the web UI are kept. Deleting a camera is now the web UI's
  job (a camera removed only from the options stays). Also documented: the
  web UI's Restart service button works by exiting the process, so under the
  add-on it needs the add-on's **Watchdog** toggle enabled to come back,
  that's now in the add-on docs, the README and the restart reply itself.
- **No more surprise browser password popups over the web UI.** When a signed-in
  page's session token expired, the next snapshot image refresh answered with an
  HTTP Basic challenge, meant for Home Assistant and scripts using RTSP
  credentials on snapshot URLs, and the browser reacted with its native
  credential dialog on top of the web UI's own sign-in form. The challenge is
  now withheld from browser page loads (images, fetches) and kept for the
  clients it exists for: headerless tools like HA's generic camera, curl, and a
  snapshot URL typed straight into the address bar.
- **A deep-sleep wake no longer strands the viewer after the camera is
  already up.** Waking a deeply sleeping battery camera can outlive the
  viewer's ask: the first UDP handshake times out, the diagnostic discovery
  sweep runs, its bursts are often what finally wake the camera, and its
  handshake gets ACCEPTED, but that proof was thrown away: by then the ask
  had expired, so the loop parked again and an awake, reachable camera sat
  idle until the player's next retry (~15 s later in the reported log). The
  sweep now reports "I reached the camera" back to the retry loop, which
  spends it on one immediate connect instead of parking. Applies when the
  udp_probe diagnostic is enabled; the deep-sleep wake itself (the camera
  answering only after repeated bursts) is the camera's nature, not fixable
  from here.
- **The camera panel explains a missing "Camera settings" tab and grows it
  back on its own.** Device settings are read live from the camera, so an
  offline camera's panel shows only the server-side Recording tab, but it
  used to do so silently (the offline notice was suppressed whenever recording
  settings rendered), and a panel opened while the camera was down never asked
  again: the tab refused to appear until the panel was closed and reopened.
  Now the panel says the camera is offline (and that the recording options
  still work meanwhile), says when the capability query failed outright, and
  re-probes by itself when the wall reports the camera back: the device tabs
  appear in place. Sleep-capable battery cameras get a settle period before
  that re-probe: "online" arrives mid-wake, and the capability sweep's
  round-trips must not fight the stream spin-up for the camera's radio.
- **Busy installations no longer lose history in the timeline and events
  views.** Every event query was capped at the newest 500–1000 events across
  ALL cameras: plenty for a quiet setup, but a camera on a busy view can log
  600+ events a day, and then the caps quietly became "the last few hours":
  the timeline fetched recent events without a date and filtered locally, so
  any day older than the cap's reach rendered completely blank; the events
  list "started" mid-morning; and a day view shared its 1000 slots between
  cameras, showing e.g. 470 of the 630 events actually on disk. The timeline
  and the events day view now ask the server for the selected day itself
  (bounded by the day, so the cap for date-scoped queries is 10,000,
  effectively "the whole day"), and wake-only records are excluded before the
  limit instead of after, so they can no longer eat list slots and then
  vanish from the reply. The no-date "recent" queries keep their caps: the
  day views are the tool for history, and they are now complete.
- **AI descriptions no longer trail off before the event does.** The ending
  of an event, the car pulling away, the visitor leaving, used to be the
  part the model was least likely to mention: frame sampling thins as an
  event runs (so the final seconds were its sparsest stretch, and a thinning
  pass could delete the newest frame outright), and the prompt pointed the
  model at the earliest frames without ever asking how things ended. Now the
  last ~10 seconds keep every keyframe (a closing window mirroring the
  protected opening, the long middle pays for the frame budget instead),
  thinning always keeps the newest frame, both prompt layers ask for the
  ending, and when the tail genuinely isn't pictured (snapshot-mode pacing)
  the request says so, so the model reports the gap instead of inventing a
  conclusion. Note: if the camera goes quiet between "person gets in the
  car" and the car actually moving for longer than `recording.post_seconds`
  (default 8), the event *closes* before the departure and no description
  can include it, raise `post_seconds` to bridge such pauses.
- **AI descriptions no longer come up empty on events with a busy start.**
  Frame capture used to stop asking for the rest of the event after three
  failed snapshots, and its per-shot deadline (5s) was shorter than the
  camera's own snapshot fallback chain, so at event start (the camera at its
  busiest, spinning up the recording streams) the three strikes could land in
  the first seconds and a minutes-long event ended with "no frames captured".
  Failed snapshots now retry for the whole event with a growing pause (4, 8,
  16, then 30s), the deadline widens after a miss so the slow-but-healthy
  path can actually answer, and the skip line reports how many attempts
  failed and the last error instead of a generic shrug. A camera with no
  snapshot support at all costs one failed command per ~30s, only while an
  event records.
- **Stale stylesheets after updates.** The web UI's stylesheet and script URLs
  now carry the app version, so browsers fetch fresh assets exactly once per
  update. Previously a phone could keep serving a cached stylesheet from
  releases ago: seen as the settings dialog's tab row clipping to a single
  line with most tabs unreachable, a layout bug fixed back in 0.8.9. If your
  phone still shows it after this update, one manual reload clears it for good.
- **"View release" goes to the releases page.** The update banner's button
  landed on the repository front page; it now opens the releases list, where
  the announced version and its notes actually are.
- **Monitor 6h/24h charts no longer look empty.** An integer overflow in the
  page's history-thinning pass discarded every sample older than one hour the
  moment the 24-hour backfill arrived, so the 6h and 24h windows only ever
  showed the last hour of data squeezed against the right edge. The full
  history (2-second detail for the last hour, one-minute averages beyond)
  now survives and the wide windows fill as intended.

## 0.9.7

### Added

- **AI event descriptions (opt-in).** Point Neolink.NET at any OpenAI-style
  vision model, LM Studio, Ollama, llama.cpp server or a hosted API, and it
  narrates your detections: while an event records, the camera's own snapshot
  command is sampled (low-res, sub-stream, no server-side video decoding) with
  the frames **spread across the whole event**: sampling starts at one frame
  per second and thins as the event runs, so a subject leaving 30 seconds in is
  in the story too, and the model is told each frame's real time offset. When
  the event closes the frames go to the model, whose
  description lands in the event's metadata (`aiDescription` in event.json and
  `/api/events`) and in the server log. Enable and configure it in Settings →
  **AI** (endpoint, model, API key, encrypted at rest, instruction prompt,
  seconds sampled per event with a hard cap of 20, answer timeout, and a
  "skip model thinking" switch for reasoning models; `<think>` blocks are
  stripped from answers either way), then opt in **per camera** in the camera
  panel's recording section: the camera toggle only exists while the global
  switch is on. Descriptions are processed one at a time on a bounded
  background queue, so a slow or dead model can never delay recording,
  streaming or anything else; if it can't keep up, extra events are skipped
  and say so in the log. A "Test LLM connection" button verifies the endpoint
  before saving. Battery-friendly by design: tentative self-wake recordings
  are never sampled, frames only flow once a real detection confirms the
  event.

  The model also **classifies every event**: GREEN (routine), YELLOW
  (suspicious, someone lingering, checking car handles, a concealed face) or
  RED (danger, a visible weapon, fighting, a break-in attempt, fire). The
  classification contract rides alongside your custom prompt, so editing the
  instruction can't break it. Descriptions and the verdict show in the web UI,
  a colored dot on event list rows and review-strip cards, and a banner with
  the verdict chip in the event players, only for events that have one, so
  cameras without the feature look exactly as before. Home Assistant gets two
  new sensors per camera: **Last AI description** (full text and metadata in
  attributes) and **AI threat level** (green/yellow/red, the automation hook),
  retained across restarts.

- **A "Last event time" sensor per camera in Home Assistant.** The moment a
  detection event starts, its start time is published as a proper
  timestamp-class sensor (retained, next to the existing Last-event id
  sensor): HA shows it as "n minutes ago" out of the box, and automations
  like "no event for 24 hours" compare it directly instead of templating the
  time out of the id sensor's attributes. The sensor is **backfilled from the
  most recent stored event** when it is announced, so it shows a time
  immediately instead of sitting at "unknown" until the next detection (a
  brand-new retained topic starts empty), and the timestamp is emitted as
  strict RFC3339 UTC (`…Z`, no fractional seconds) so HA never rejects it.

  Any **vision-capable** model your backend runs will do. Three
  interchangeable backends: **OpenAI-style** (LM Studio, llama.cpp server,
  hosted APIs), **Ollama** (native /api/chat, base64 images) and
  **Anthropic-style** (the Messages API, Claude with an API key, or any proxy
  speaking that shape; blank endpoint means api.anthropic.com, and each
  backend keeps its own encrypted key). All three
  keep their own endpoint/model settings; a Backend selector in Settings → AI
  picks which one handles events, and the test button exercises whichever is
  selected.

  The feature is labelled **EXPERIMENTAL** wherever it appears (Settings → AI,
  the per-camera toggle, the description banner), in its own violet pill, so
  it never reads as the same promise as the amber BETA tags. There is now a
  full guide:
  [docs/ai-descriptions.md](docs/ai-descriptions.md), how the frame sampling
  and classification work, how to enable both switches, and how to get good
  answers (more frames = a better description; tune the prompt to your
  property). Opening an event while its description is still being generated
  now says so, "AI is describing this event…", instead of showing nothing
  until the text quietly appeared later.

- **The server-settings dialog is wider** (1020px) so all nine tabs sit on one
  line again: Notifications and AI had pushed the row to wrap.

- **Server settings grew up: more of config.json is editable from the UI, and
  everything is validated.** Newly surfaced, **wake hints** (syslog port, the
  push-decoy TCP ports and the listener bind) in Settings → General; the
  recording **fast tier** (`clips_path`), **archive tier** (`archive_path`)
  and **segment size cap**; and the full **MQTT connection**: broker, port,
  TLS, username, a write-only password (never sent back to the browser, blank
  keeps the stored one), discovery + prefix, base topic, client id,
  keep-alive and max packet size, MQTT can now be set up from the UI, not
  just tuned. Every field validates as you type (bad entries flag the field,
  explain the allowed range and disable saving) and the server re-checks
  everything: ports must be 1–65535, the RTSP and web ports must differ, bind
  addresses must be real IPs, the web port can no longer be zeroed from the
  UI it serves, and the whole candidate config still passes the normal loader
  before it replaces the file. The loader itself now validates `wake_hints`
  too, so a hand-edited bad port or bind fails at startup with a clear
  message instead of a listener crash-loop.

- **Wake hints without a logging firewall: the DNS-override push decoy.** The
  router wake-hint feature no longer requires OPNsense/pfSense: set
  `wake_hints.push_ports` (e.g. `[443, 53]`) and Neolink itself plays the
  Reolink push service: add a DNS override on any router or DNS server that
  supports one (OpenWRT, Pi-hole, AdGuard Home, dnsmasq, …) pointing
  `pushx.reolink.com` at the Neolink host, and the camera's own event push
  lands on Neolink and becomes the instant wake signal. The connection alone
  is the trigger (nothing is decrypted or answered), retry bursts are
  throttled to one hint, and both hint sources can run side by side. The
  trade-off is honest and documented: pushes redirected to the decoy never
  reach Reolink, so app notifications stop for those cameras, Home
  Assistant, fed by Neolink over MQTT, takes over as the notification
  channel. Full recipe in docs/battery-cameras.md (option B).

- **A "sleep now" button on the battery-camera chip.** Done watching before the
  budget runs out? One click releases the stream and lets the camera doze off,
  instead of leaving it awake for the rest of the viewing window. Pressing it
  while "held awake" also clears keep-awake: sleep means sleep. The chip
  itself moved to the tile's bottom **center** (it used to sit on the player's
  own corner controls), its countdown now ticks every second instead of
  jumping with the 10-second poll, and hitting 0:00 releases the camera that
  instant, not up to ten seconds later, and it says "to save battery".

### Changed

- **Suspend moved into the camera dialog's header.** Instead of its own section,
  suspend is now a compact right-aligned button in the camera-settings dialog's
  title bar, always in reach, wherever the panel is scrolled. Clicking it shows
  the same privacy warning as before (suspend only stops Neolink.NET; the
  camera's own SD/cloud recording keeps running) as a confirm card, now with a
  **"Do not show me this again"** option. The choice is honored everywhere:
  with web sign-in it is stored on your account, so it follows you across
  browsers and devices; without accounts it is remembered per browser. Ticking
  the box and then cancelling does not store anything, only confirming does.
  Resuming got the same discipline: the header button is the panel's one
  resume control (the SUSPENDED section is informational now, not a second
  button), and a suspended tile no longer resumes on a stray click anywhere,
  its overlay carries an explicit **Resume** button, exactly like the battery
  tile's "Wake & watch". Inline validation messages across the settings
  dialogs were also restyled: left-aligned under their own field instead of
  ragged right-aligned text across the whole row.

- **A single click no longer wakes a sleeping battery camera.** Waking costs
  charge, so it now takes the explicit "Wake & watch" button: a stray click
  anywhere else on the tile spends nothing. A camera that is already awake
  keeps the whole-tile click to start watching, because that costs no extra
  battery.

### Fixed

- **Home Assistant add-on: cameras behind an NVR couldn't pick their channel.**
  Cameras configured through the add-on's Configuration tab had no way to say
  which NVR channel they are, the options schema rejected the field and the
  launcher stripped it even when added by hand, so every camera behind the
  same NVR or Home Hub address landed on channel 0 and showed the first
  camera repeated. Each camera entry now takes an optional `channel_id`
  (0–255, Reolink counts from 0; the add-on validates the range at save
  time), carried into config.json: the key the app has always parsed; stable
  and beta manifests both. Entries without it are written byte-for-byte as
  before, and hand-managed config.json setups (empty add-on camera list) stay
  untouched. An out-of-range or non-numeric `channel_id` in a hand-edited
  config.json now fails with an error naming the camera and the legal range
  instead of an anonymous "Failed to load config". The launcher's
  options-to-config mapping is now exercised in CI against fixtures on every
  build, so a mapping typo can never ship an image that crash-loops at boot.

- **No more "classic finalize failed (no video samples)" warnings for empty
  captures.** A wake event's preview writer can open against the parked sub
  stream and never receive a frame; finalizing that init-only file then warned
  about footage that was about to be discarded anyway. A capture with no video
  now skips finalization quietly: the event-level log lines already tell the
  story.

- **Battery cameras no longer get the scary HTTP-API warning.** Argus-family
  battery models usually expose no HTTP API at all, but the "not answering:
  overload or firewall?" warning treated that normal state as an outage (and
  repeated every half hour). For sleep-friendly battery cameras it is now a
  single informational line saying the silence is expected and what still
  works; the full warning remains for mains cameras, and returns even for a
  battery model if its HTTP API is ever seen answering.

- **Discarded detections say why, instead of vanishing.** A detection push the
  recorder dropped, outside the capture schedule, every label unticked in the
  camera's event types, or unable to confirm a tentative wake recording, was
  discarded in complete silence, making "my person detection never got picked
  up" undiagnosable. Each discard now logs one line naming the push's labels
  and the exact reason (throttled to one per reason per minute; events-off
  stays at debug since that state is deliberate).

- **Router wake hints ignore everything that isn't a battery camera.** A
  mains-powered camera calls the same Reolink push service on every event, so
  the hint listener logged an INF "router saw ..." line for each of those
  connections, for a camera hints can never help, since it is always awake.
  Hints now route (and log) only for battery cameras; everything else drops
  to debug-level.

## 0.9.6

### Added

- **Router wake hints: your firewall can tell Neolink a battery camera just
  woke, instantly.** On a PIR event the camera itself opens a TLS connection
  to Reolink's push service (that is how the phone app gets notified), and
  the router, as the camera's gateway, sees it the moment it happens. Point
  the router's firewall log at Neolink (OPNsense/pfSense remote syslog +
  `"wake_hints": { "syslog_port": 5140 }`) and a logged TCP/443 state from a
  camera's IP becomes an event-grade wake signal: Neolink connects at once,
  even in the re-arming window right after a previous wake where the ping
  scan is structurally blind. The attempt is the signal, so a block+log rule
  works too: instant wakes on a cloud-isolated camera. Push notifications
  must be enabled for the camera in the Reolink app (that is what makes it
  call the push service); with push off the ping scan simply carries on
  alone. Only new TCP/443
  states count (validated live: the camera also bursts UDP to the p2p host
  ~30-45 s after each wake as it re-registers its remote-wake channel,
  treating that as a hint would never let it sleep), and a hint that leads to
  a connect with no detection is called out as `HINT MISFIRE` and raises an
  escalating cooldown, so a too-broad rule cannot drain the battery. Anything
  else that knows the camera is up (a Home Assistant automation, an external
  PIR) can feed the same path: `POST /api/cameras/{name}/wake-hint`. Recipe
  in docs/battery-cameras.md.

  With hints flowing, the ping scan becomes **hint-corroborated**: router
  logs showed these cameras waking their radio every 5-14 minutes for ~20 s
  of cloud housekeeping, indistinguishable from a real wake from the
  outside, and each scan connect onto one wakes the camera fully. While the
  router has reported an event push within the last 2 hours, a scan edge
  with no accompanying hint is now treated as housekeeping and skipped (a
  real event's push follows radio-up by ~4 s and connects via the hint
  path). Self-disabling: no hint for 2 hours and scan-only connects resume
  exactly as before, so a broken syslog pipe never blinds the scan.

- **Right-click a single camera's view for "stats for nerds".** On
  `/cameras/{name}` the right-click menu used to offer a camera picker, which
  only contradicted the address bar; it now opens a live technical readout of
  the stream instead (the picker stays on the camera wall, where picking a
  camera means something). It reports the decoded resolution and codec,
  measured framerate, decoded and dropped frames, buffer depth against the
  adaptive jitter target, playback speed, live and average bitrate with a
  one-minute sparkline, fragment delivery cadence, and the connection's state
  and uptime. Crucially it keeps two failures apart: **dropped frames** mean
  this device can't decode fast enough, while **skips** mean footage never
  reached the browser at all (server or network), and a plain-language verdict
  at the bottom says which one you're looking at. A **copy** button puts the
  whole readout, plus the browser version, on the clipboard for bug reports.
  Right-click again, or the ✕, closes it.

- **A suspended camera can be resumed with one click, right where you see it.**
  The *suspended* badge in the sidebar and the *suspended* overlay on the tile
  and the camera's own page are now buttons: clicking any of them resumes the
  camera in Neolink (no more digging into its settings). The settings panel's
  resume control still works too.

- **Browser alerts gained system and per-camera-offline alerts, and an All
  button.** The in-app alerts panel (Settings → Alerts) now mirrors the email
  notifications: a **System alerts** section, *storage full / recovered*,
  *server overload*, *recording write failures*, all on by default, and a
  per-camera **offline** toggle sitting beside each camera's detection chips, so
  you're notified in the browser when a camera drops off the network or comes
  back. Each camera also gets an **All** button to switch every detection type on
  at once. Offline alerts are debounced (a brief reconnect won't fire) and skip
  battery cameras that are just dozing. To feed the two conditions the browser
  can't see for itself, `/api/features` now reports `overload` and `writeFailure`
  (the same sustained-high-CPU and recent-write-error signals the email alerts
  use).

- **Wi-Fi signal icons in the sidebar and on the camera page.** Every
  Wi-Fi-connected camera now shows the classic arc glyph next to its name, lit
  to the current signal level (red when weak); the exact reading is in the
  tooltip and spelled out in the camera page's device bar. Readings come from
  the camera's HTTP API where available, tolerant of every known reply
  dialect, including firmwares that quote the number as a string, and from the
  Baichuan protocol's own Wi-Fi query everywhere else, so HTTP-less models
  (Lumus, battery doorbells) get the icon too.

  Cameras disagree about what they report: dBm, bars, or a percentage. Each
  reading now carries the unit it arrived in and is converted to a level once,
  where the source is known, instead of the unit being guessed from the number's
  size when the icon is drawn: guessing meant a "3" read as three bars whether
  it meant bars or 3%, and a full-signal 5 on a 0-5 scale was drawn as *empty*.
  The dBm bands now follow Reolink's own wording (better than -60 excellent,
  -70 good, -80 fair), so the icon no longer reads consistently weaker than the
  Reolink app. Both the sidebar and the camera page take the same reading in the
  same order, so they can't disagree, and the tooltip stops flipping between
  units. Readings refresh every 30 seconds while the camera is connected, are
  hidden while it is unreachable rather than showing hours-old signal, and
  survive a battery camera's nap (which never wakes it). A camera that doesn't
  answer the Baichuan query is left alone until its next connection instead of
  being written off for good.

  **Cameras on a cable get a network-jack icon** rather than a blank space,
  because "wired" and "no signal" are different things and looked identical
  before. The camera's own answer decides it: the HTTP API's active-link
  report, or the link type it announces over Baichuan (which a wired camera
  sends without any signal, and which used to be discarded). Once a camera is
  known to be wired it is no longer asked for a Wi-Fi reading at all.

- **Battery cameras: self-wake footage lands on the Timeline, at zero battery
  cost.** A new per-camera switch, *Record wake events* (on by default, in the
  recording settings' CONTINUOUS section), tapes whatever the camera streams
  during its self-wakes and viewing sessions into ordinary timeline segments.
  The tap is passive by construction: it only writes frames that are already
  flowing and never counts as a video consumer, so it cannot wake the camera,
  extend a hold, or block parking, the usual timeouts still release the camera,
  and the segment simply closes on the silence. The result is a timeline of
  islands around each wake, with honest gaps while the camera sleeps; the
  footage follows the continuous retention and archive settings.

- **Battery cameras: a keep-awake override, right on the camera.** A camera
  that is normally allowed to doze can be held awake for a chosen stretch,
  a 0-24 h slider in its setup, for the times you want it responsive (guests,
  deliveries). The tile says so while it costs charge, and everything returns
  to battery-friendly behavior when the window ends.

### Changed

- **Camera settings: the panel's cards no longer reshuffle as they load, and
  SUSPEND has a fixed home at the top right.** The controls tab used flowed CSS
  columns, so every section that lazy-loaded (streams table, picture settings,
  HTTP extras) re-balanced the layout and moved the cards around, including
  the one you were about to click. The tab now uses two explicit columns with a
  fixed order: device configuration on the left (streams, lights, picture,
  on-screen display…), actions and toggles on the right, led by SUSPEND, with
  MAINTENANCE last. On narrow screens the two groups stack.

- **The Camera settings tab no longer waits for the camera before you can open
  it.** Opening a camera's settings used to show a "querying the camera" banner
  across the panel, with the Camera settings tab missing entirely until the
  probe finished, so the tab appeared under your pointer part-way through.
  The tab is now there from the start and is selectable immediately, carrying a
  small spinner while the camera is being queried, and the explanation moved
  inside it: you only read about the wait if you actually went looking for the
  controls. The Recording tab, which needs nothing from the camera, is no longer
  pushed down by a banner about something else.

- **Live view starts much faster, especially with several tiles at once.** Each
  camera now keeps its most recent group-of-pictures (the last keyframe and the
  frames after it) buffered on the server, and a newly opened stream is handed
  that buffer immediately. Before, a fresh viewer had to wait for the camera's
  *next* keyframe, 2 to 4 seconds on typical Reolink settings, before any
  video could decode, and on a dashboard refresh every tile waited its own. With
  the buffer, the first frame now arrives within a few milliseconds of
  connecting (measured 7-20 ms against a live camera, and a full second of video
  primed inside ~220 ms), so playback begins almost at once. Live tiles also show
  the camera's snapshot as a poster the instant the page loads, so the grid paints
  real frames while the streams spin up instead of sitting on "connecting…".
  The buffer is session-scoped: it is discarded the moment the camera's
  connection ends, so opening a camera that has since gone offline (or dozed
  off) no longer replays a second of stale footage and freezes.

- **Battery cameras guard their charge aggressively now.** A sleep-friendly
  camera's tile no longer opens its stream automatically: it shows the last
  snapshot with a *Wake & watch* button, so a dashboard refresh can't silently
  wake (or hold) the camera; each view is bounded, with the countdown spelled
  out on the tile ("view ends in 1:47 to spare battery"). Once nothing needs
  the video, the camera is released after 10 s (down from 30) and a viewer's
  demand lingers for 5 s (down from 20). `always_on: true` opts a battery
  camera out of ALL of this, it is treated exactly like a wired camera (no
  parking, no view budget, no wake probing), pinned by a self-test so battery
  work can't regress it.

- **24/7 recording is off the table for a battery camera that is allowed to
  sleep, enforced, with the reason shown.** Taping around the clock would
  hold the camera awake until the battery dies, so for these cameras the
  *Record around the clock* toggle is disabled with an explanation (set
  *Always on* to enable it, sensible only on constant power), the API refuses
  the switch, the Home Assistant switch bounces with a logged reason, and the
  recorder itself ignores a stale `continuous: true` left in settings.json,
  it never demands frames, so the camera sleeps regardless of what old state
  claims. *Record wake events* (above) is the battery-safe replacement.

- **Battery cameras: the sleeping camera is now watched by listening to the
  network, not by knocking.** Wake detection previously probed the camera,
  and on wake-chip models the probes themselves kept it from sleeping. It now
  reads the pattern in plain ping round-trips: a dozing camera's Wi-Fi module
  answers in a power-save sawtooth (hundreds of ms, ramping), while a woken
  processor answers flat and fast, so a run of fast replies IS the wake, no
  packet ever sent that the module wouldn't answer in its sleep. Detection
  runs a steady 3 s scan and falls back to the old transport probe on networks
  where ping goes unanswered. Verified against recorded traces of a real Argus
  Solar sleeping, waking on PIR, and streaming.

  Short wakes are caught too: once a single fast reply lands, the remaining
  confirm probes burst at 1 s (safe, a fast reply means the radio is already
  out of power-save), so a wake is confirmed ~3–5 s after the radio goes flat
  instead of ~9 s. A camera that idles with its radio napping answers a fresh
  PIR trigger with only a brief flat blip, and a live test showed the steady
  cadence walking right past one. Fast runs that still end short of the
  confirmation are now logged (`brief fast-ping blip`) and counted in the
  wake diagnosis, so a missed event visibly separates "the wake was too short"
  from "the camera's PIR never fired".

  The scan is also **self-skeptical**: an idle-awake camera's radio power-save
  pings just like the sleep pattern, so right after a session the scan could
  read "asleep" on a camera that never dozed, connect on its next flat run,
  and re-wake it, a loop that never let it sleep (caught live). Every
  wake-scan connect that yields no detection now raises the next park's
  arming requirement and settle time (up to ~96 s of uninterrupted sleep
  pattern, capped low, because an over-skeptical scan sits unarmed and
  missed a real event in testing), so the camera is left alone until it
  genuinely sleeps; one real catch resets full sensitivity. The same loop
  also let our own synthetic wake marker "confirm" a lingering tentative
  recording (an event with no labels at all): a wake marker can no longer
  confirm, relabel, or extend any running event.

  And the biggest disturber turned out to be Neolink itself: **background
  HTTP and ONVIF polling now goes radio-silent for a camera that is sleeping
  on purpose.** Wi-Fi signal warms, best-effort HTTP feature reads and ONVIF
  discovery retries were hitting the parked camera every few seconds to
  minutes, traffic that keeps its radio out of power-save (faking the wake
  pattern) and can keep the camera itself from ever dozing off. While every
  stream of a sleep-friendly camera is parked, those pollers no longer send
  a single packet; the panel simply shows the last known readings. Explicit
  user actions (SD-card browse) still get their try.

### Documentation

- **UDP-only battery cameras need host networking in Docker: now documented as
  a requirement, not an aside.** Their Baichuan handshake carries the client's
  port inside the packet and their discovery relies on LAN broadcast, so neither
  survives a bridge network: the camera times out while every TCP camera on the
  same server works fine. `network_mode: host` / `--network host` is now listed
  alongside `uid` and `"udp": true` in the *UDP-only battery models* section
  (with the reason, the cost, no container isolation, no port mapping, and how
  to recognize the failure in a discovery sweep), and echoed in
  `config.example.json`, `docker-compose.yml`, the README troubleshooting list,
  the Unraid notes, and the Home Assistant add-on docs (where host networking is
  unavailable, so these cameras need the plain Docker image).

### Fixed

- **PIR-grade detections from battery cameras are Motion events, not silently
  discarded.** Battery cameras (Argus line) report a wake's detection as
  Reolink's non-AI bucket: AI type `other` on the wire, the event the
  Reolink app shows as plain "Motion". Neolink passed the token through as a
  raw `other` label that no event-type filter allows, so on those models
  every wake-capture recording was discarded even with Motion enabled, and
  each discarded wake counted as fruitless, needlessly escalating the scan's
  skepticism and the wake-hint cooldown. `other` now maps to the `motion`
  label: wakes confirm as Motion events out of the box, and person/vehicle/
  animal labels still apply whenever the camera's own AI classifies.

- **Wake sessions no longer give up before the camera's late detection
  push.** Battery cameras start capturing before they classify and phone
  home, the detection push measured up to ~25 s after the PIR, but a
  wake-opened session used to leave after ~10 s of quiet, one push short of
  confirming, and the footage was discarded mid-event. A wake-opened session
  that has not seen its detection yet is now held up to 30 s (matching the
  confirmation window); on scan-opened sessions the first detection ends the
  hold, so confirmed catches cost no extra awake time, while hint-opened
  sessions record the full 30 s: the router said an event is happening, and
  a detection whose motion clears in seconds must not cut the footage short.
  A router wake hint arriving mid-session (the camera phoning home again,
  another event) restarts the wait either way. The tentative recording's closing timer also survives the session
  now: it used to die with an early disconnect, leaving the tentative event
  open with no end until the next session flushed it.

- **A self-wake only becomes a stored event if the camera's own event-type
  selection says so.** Wake-triggered recordings used to be kept
  unconditionally: every squirrel that tripped the PIR became a "Wake
  detected" video. A self-wake now records *tentatively*: nothing is announced,
  and the footage is kept (and only then announced, reaching back to the wake
  itself) when a detection the camera's event types allow arrives within the
  window; otherwise it is deleted as if it never happened. Confirmed events
  are ordinary detection events, "Human detected", never "Wake", and
  wake-only records (including ones stored by older versions) no longer appear
  on the events list at all: wakes belong to the Timeline, via *Record wake
  events* above.

- **Two browser windows no longer disagree about a camera's state.** The
  dashboard's status poll had no timeout of its own, so a single hung request
  (default: 100 s) could freeze one window's view of the world, one browser
  showing a camera asleep while another showed it live. Polls now time out
  after 8 s and simply retry.

- **A camera's name can no longer be squeezed out of the sidebar.** A UDP
  battery camera wears enough badges (UDP, BETA, battery, Wi-Fi) that the name
  itself was flexed down to zero width. Badges now wrap to a second row and
  the name always keeps room.

- **Wake-capture actually catches events now: validated end to end against a
  live Argus Solar.** Four compounding defects, all found by instrumenting a
  real camera:
  - *False wakes:* the liveness probe's 2 s timeout misread an awake camera's
    slow answers (up to 1.9 s measured; 4.9 s while the processor boots) as
    "asleep", and the next answer became a phantom "camera woke itself":
    Neolink reconnecting every ~3 minutes around the clock, draining the very
    battery the feature protects (the drain reported in issue #44). The timeout
    is now 6 s.
  - *Blind probing:* some models (Argus Solar; likely the issue-#44 doorbell)
    answer discovery from a low-power chip through a LIGHT sleep stage, so the
    edge detector never saw them sleep, and our own 30 s probing held them in
    that stage. Probes now back off progressively (30 s doubling to a 10 min
    ceiling, with gentler 1 s hello bursts) until the camera reaches DEEP
    sleep, where it goes probe-silent and its next self-wake becomes
    detectable.
  - *Recording nothing on a catch:* a wake-triggered session used to wait for a
    detection push that arrives late or never (measured 25 s after the PIR on a
    real catch; never, when the subject already left frame): 20 s of connected
    silence, then disconnect, clip lost. A self-wake now records immediately
    from the first keyframe as a "wake" event; a detection push extends and
    relabels it.
  - *Battery misclassification:* the one 3 s login-time battery query silently
    missing left the camera treated as mains all session (long idle grace, no
    battery reading anywhere). The camera's own battery pushes and the
    capability probe now both heal the flag within seconds.
  Every wake-capture cycle also reports its evidence at Info: a `[wake-diag]`
  verdict separating a real self-wake from our-probe-woke-it from a false
  asleep reading (with probe round-trips, the camera's own sleepStatus on
  arrival, and time to first frame), a "held awake by …" line naming whatever
  keeps a battery camera from sleeping, and park exits that say what pulled the
  camera back up. The sleep-friendly idle release also dropped from 60 s to
  30 s (battery cameras: 20 s).

- **A live tile no longer paints a stale snapshot, and the video fades in
  instead of cutting.** The still shown while a stream spins up could be
  arbitrarily old: when a camera could not produce a fresh frame, the server fell
  back to its last cached one with no age limit whatsoever. That fallback was the
  common case rather than the exception, because a tile asks for its still at
  exactly the moment an on-demand or dozing camera cannot answer, so a morning
  frame could sit on the wall all afternoon, and the live feed then snapped to
  reality in one jarring cut. The snapshot endpoint now takes a `maxStale` bound
  (five minutes by default; the camera wall asks for two) and serves nothing past
  it, on the grounds that a black tile is honest where an old scene is not. The
  still is also its own layer now instead of the video element's built-in poster,
  which could never be blended with the first live frame: the video dissolves in
  over a quarter of a second. And once a stream has gone live, the still is
  retired for good, so a flaky camera no longer flashes an old frame back over
  its own frozen, and newer, last frame on every reconnect.

- **Idle CPU cut ~5x; the periodic spikes reported against 0.9.5 are gone.**
  Profiling an idle server showed the system monitor's 2-second sampler was the
  single largest CPU consumer in the whole process: reading the process handle
  and thread counts forces a full process-information snapshot on every tick
  (a /proc enumeration on Linux, a system process-table query on Windows), the
  disk-space probe is a statfs that can be a network round trip on NAS-mounted
  volumes, and, when recording is enabled, the recordings tree was re-sized
  file-by-file every 60 s. On small Docker hosts this surfaced as CPU spikes to
  ~30% of a core every half minute even with no streams and privacy mode on.
  The 2 s tick now reads only cheap direct counters (CPU time,
  working set, GC stats); handle/thread/disk gauges refresh once a minute, and
  the recordings walk runs every 10 minutes. Measured on an idle one-camera
  server: average idle CPU 0.85% → 0.17% of a core, and the spike magnitude and
  frequency each dropped several-fold. In the same pass the 20 s MQTT refresh
  stopped re-sending retained states the broker already has (identical payloads
  are now deduplicated at the publish layer, with the cache cleared on every
  reconnect so a restarted broker still gets everything back), and the battery/
  night-vision/PIR polls it ran against the camera on every tick, real
  Baichuan round-trips, now run once a minute instead; changes made through
  HA or the web UI still publish immediately, so the minute is only the ceiling
  for changes made in the Reolink app.

- **UDP battery cameras: acks now name exactly which packets are missing, so
  the camera resends only those, selective repeat, as the protocol
  provides for.** After a packet went missing on Wi-Fi, our cumulative-only ack
  left the camera blind to everything we already held past the hole, inviting it
  to retransmit its whole send window. The ack's truth table (one byte per
  packet after the acknowledged one: held or missing) now tells it exactly which
  packets to resend. Found while investigating an Argus MagiCam that streams as
  a slideshow, which turned out to be that model's firmware (see below), but
  the ack gap was real and is fixed.

- **A saturated battery-camera transport now diagnoses itself in the log and in
  stats-for-nerds.** Some battery models (Argus MagiCam) re-send every UDP data
  packet ~3x regardless of acknowledgment and ship less video than their single
  1080p encoder produces: every client stutters, the official app included.
  When over half the received packets are retransmit copies, the session now
  says so once, at Info, naming the cause instead of leaving a mystery; the
  stats-for-nerds verdict likewise distinguishes "the camera is sending less
  video than the stream needs" from device- or network-side trouble. The
  per-second UDP state line also gained a duplicate counter, and each session
  logs any unexpected source endpoints, both future captures' first questions.

- **Clicking the zoom buttons quickly no longer resets the view.** Two fast
  clicks on the +/− pill fired the browser's double-click event, and the
  video's double-click-to-1:1 gesture caught it, snapping a freshly zoomed
  image straight back to 100%. Double-clicks on any on-video control are now
  ignored by that gesture; only double-clicking the picture itself restores
  1:1. Applies everywhere the zoom pill exists: live tiles, the quick-view
  pop-up, event players and the timeline monitor.

- **An offline camera's tile says so.** Opening a camera that is actually
  unreachable used to sit on the player's eternal "connecting…". The tile (and
  the quick-view pop-up) now shows an *offline* overlay instead, like the
  suspended and privacy states, and the live view returns by itself once the
  camera answers again. Sleeping battery cameras still show "connecting…",
  because opening their stream genuinely wakes them.

- **The battery level icon shows even while charging.** A camera that reported
  "charging" swapped the battery glyph for a lightning bolt, so cameras that
  charge continuously (doorbells on wired power) never showed their level at a
  glance. The glyph with its fill bar now always renders, with a small bolt
  beside it while charging, and the camera page's device bar gained a Battery
  item alongside the new Wi-Fi one.

- **Battery cameras: wake-capture no longer misses events on models whose
  low-power wake chip answers discovery** (reported with the battery Video
  Doorbell, issue #44). Wake detection worked by probing until the camera
  stopped answering ("asleep"), then treating the next answer as "it woke
  itself". Some battery models answer the discovery hello even while asleep,
  the same mechanism the Reolink app uses to wake them remotely, so the
  detector never armed and real motion events passed unseen; worse, a single
  probe lost to Wi-Fi power save *did* arm it, and the next answered probe
  manufactured a false "camera woke itself", making Neolink connect and wake
  the camera it was trying to let sleep. Arming is now debounced (two
  consecutive unanswered probes), and every probe result plus the camera's raw
  discovery reply is logged at Debug level so unfamiliar wake behaviors can be
  diagnosed from the log.

- **Battery cameras: each wake costs far less charge.** Three compounding
  drains, all fixed: every served stream ran its own wake watcher and connected
  on every wake (two probing loops, two full sessions, now exactly one, the
  stream that records the event; other streams connect only when a viewer opens
  them); capability discovery re-ran its whole probe fan-out on every
  reconnect (now cached across naps for battery cameras); and after the event
  the session lingered a flat 60 seconds before letting the camera sleep (now
  20 seconds for battery cameras, while a detection is actively firing the
  session stays up, so event clips still run to their natural end). Together
  with the false-wake fix above this addresses the battery-drain reports where
  a solar panel could no longer keep up.

## 0.9.5

### Fixed

- **SD playback failures show WHY** instead of a silently black player: a fetch
  the camera refuses now overlays "Playback failed" on the player with a pointer
  to the server log, and the log names the reason. Notably: the Video Doorbell
  WiFi's firmware advertises recording download but its HTTP Download handler
  crashes (verified against the camera: it drops the connection even for a
  parameterless Download, while Search and Snap on the same session work), so
  its SD list shows, but the clips themselves can only be viewed in the Reolink
  app until Reolink fixes the firmware. Other models are unaffected.

- **SD-card recordings actually play (and download)**: two independent bugs.
  Downloads failed with an empty 400: the UI sends `?dl=1` and ASP.NET's
  boolean binding rejects `1` before the handler even runs, so nothing hit the
  logs. And playback never started at all: the camera serves a recording
  strictly sequentially (no byte ranges) while its MP4s keep the index (moov)
  at the END of the file, a browser streaming from the front never finds the
  index and waits forever. Normal-size recordings now spool to a server temp
  file first and are served with full range support: playback starts after a
  short fetch, scrubbing works, and the browser's range probes hit the same
  spooled copy instead of re-downloading from the camera (kept 10 minutes,
  cleaned automatically; very large files stream directly as before).

- **SD-card browsing works on the Video Doorbell WiFi**: that firmware returns
  each recording's `size` as a quoted string (`"16058135"`) rather than a
  number, and the parser's numeric cast threw on the first entry, failing the
  whole day's search and reading as "N entries but none usable" even though the
  recordings were right there. Size (and the SD-card capacity/free fields) are
  now read tolerantly, so a number or a numeric string both parse.

- **HTTP features no longer vanish on Wi-Fi cameras that are actually fine**:
  Wi-Fi cameras drop idle keep-alive connections silently (power save, AP
  roam), no TCP reset, so a pooled connection can be a corpse. Requests
  written into one waited out the whole 10s command cap for a reply that
  never came, reading as "camera HTTP API did not reply" streaks against a
  camera that answers a fresh connection in milliseconds. Idle camera
  connections are now retired after 30 seconds (a sweep after a quiet period
  starts on fresh TCP, about 1ms on a LAN), and connects get their own 5s
  bound so a dropped SYN fails fast. A camera command that fails on a reused
  (dropped) connection is also retried once on a fresh one: the retirement
  above is preventive; the retry recovers the miss that slips through. The
  "HTTP API is not answering" warning stops claiming "the port is open": a
  no-reply timeout can't tell a slow camera from dropped packets, and the
  advice now mentions firewall/VLAN/Docker networking as suspects.

- **HTTP features never fail silently again**: the camera-settings panel shows
  every HTTP-backed section (picture, volume, OSD, sensitivity…) blank when
  the feature sweep reads nothing. A recent change that fails the sweep fast on
  an unreachable HTTP API also, unintentionally, stopped the "not answering"
  warning from firing: leaving "no settings, no error" with no clue why (the
  camera still streams fine over Baichuan, which masks it). The sweep now logs
  one clear warning when it comes back completely empty on a real transport
  failure, naming the likely causes (HTTP disabled on the camera, or
  firewall/VLAN/Docker dropping HTTP traffic).

- **Camera settings no longer randomly load "limited"**: the panel's HTTP
  feature sweep (picture, OSD, quick replies, volume, presets, sensitivity…)
  stopped at the first slow answer, one mid-sweep timeout armed the general
  60-second HTTP backoff, blanking every remaining section AND the entire next
  panel open. The sweep now forgives its first two failures (the remaining
  sections still get their try; a dead camera costs two timeouts, not ten),
  and the last good sweep is cached per camera: whatever a sweep can't read is
  filled from the cache, so a busy camera costs freshness of near-static
  config, not whole panel sections. The whole sweep also answers within 25
  seconds no matter what (late steps fill from the cache), and failures are
  only forgiven once a login has succeeded: a camera with no HTTP API at all
  fails fast instead of stacking login timeouts.

- **No more "Cannot reach http://127.0.0.1:8655 … 15 seconds elapsing"**: the
  web UI gave every request to its own server a blanket 15-second budget,
  below what a legitimate SD-card file search or a slow settings sweep takes,
  so the UI cancelled its own server mid-work and blamed the connection.
  Each call now brings a budget matched to its work (settings 30s, SD file
  search 95s, always above the server's own internal budget), and a genuine
  timeout reads like one: "the camera is taking too long to answer", not a
  loopback URL.

- **Flip/mirror changes show in the panel reliably**: the camera applies
  flip/mirror by restarting its video pipeline, and the panel's re-read could
  race that restart, the camera echoed the pre-write value and the toggle
  looked like it hadn't taken. A confirmed write now outranks the camera's
  echo, in the panel and in the server's feature cache.

- **Flip/mirror toggles only show when the camera can actually flip**: the
  panel offered them whenever the camera's ISP config carried rotation and
  mirroring values, but firmwares echo those fields even on models that
  don't support flipping (the Elite WiFi line), leaving toggles that silently
  did nothing. The gate is now the camera's GetAbility table (ispFlip /
  ispMirror, the authoritative "does this model actually have it" source,
  the same one the auto-track control trusts); some firmwares list the fields
  even in their ISP range table, so the range alone wasn't enough. Cameras
  whose ability table can't be read fall back to the range check, then to the
  old behavior. The Home Assistant flip/mirror switches follow the same gate
  automatically.

- **SD-card browsing works on busy cameras**: the file search asked the camera
  to walk its ENTIRE day in one query, an event-heavy doorbell that is also
  encoding streams can't finish that inside any budget, so the calendar
  answered and the file list never did. Worse, the timeout armed the general
  HTTP backoff, making the "hit refresh to retry" advice silently do nothing
  for a minute. The search is now paged into four 6-hour windows (short walks;
  a failed window costs a gap, not the day, and a partial day still shows),
  failures log at Info so "the server log has details" is actually true, and a
  failed search no longer poisons the backoff: refresh really retries. SD
  browsing is an explicit user action, so it now also runs even while the
  general HTTP backoff is armed, and a camera with no working HTTP API at all
  (some models simply have none) answers with the "can't be browsed" banner
  immediately instead of walking every search window into a timeout.

### Changed

- **The camera rail gains a settings button**: the on-video rail on the
  maximized tile (below the zoom pill) now ends in a gear that opens that
  camera's settings dialog, no trip back to the sidebar. Because settings
  apply to every camera, the rail now shows on every maximized tile, not just
  PTZ/talk-capable ones. On touch the rail also fades after a moment of
  stillness exactly like the zoom pill (any tap on the video brings both
  back): a rail in use, pad open or talking, never fades away.

- **On-video controls get out of the way like a video player's**: on the
  maximized (or browser-fullscreen) tile, a still mouse now fades ALL the
  on-video chrome after a moment, the toolbar, the camera rail (PTZ + mic),
  the zoom pill, and the cursor itself, and any mouse movement brings it
  straight back. The camera rail is also hover-revealed like the rest of the
  chrome instead of sitting ghosted on the video permanently, and the zoom
  pill now shows GHOSTED on every zoom surface (live tiles, quick view, the
  event pop-up, the Events page, timeline monitors) reaching full strength
  only while the mouse is actually on it. Touch keeps its tap-revealed
  behavior everywhere: there is no cursor to go still.

### New

- **Picture settings over ONVIF for cameras without the Reolink HTTP API**
  (beta): models like the Lumus line expose no Reolink HTTP CGI, so the picture
  sliders (which ride that API) were simply absent. When a camera has no HTTP
  API, or its HTTP API can't be reached, brightness, contrast, saturation,
  sharpness and the day/night (IR-cut) filter are now read and written over
  ONVIF instead, the standards-based imaging service the camera already speaks.
  Strictly a fallback: a healthy HTTP camera never touches the ONVIF path.
  Values are scaled to the same 0-255 the HTTP path uses (from the camera's own
  ONVIF ranges). The endpoint is the Baichuan host, probed on Reolink's ONVIF
  port 8000 first, then port 80, overridable with a per-camera `onvif_address`
  (port 80 only half-proxies ONVIF on many Reolink firmwares: the device service
  answers but the media service 502s or times out, so 8000 is tried first). Home Assistant gets the same entities over MQTT (brightness,
  contrast, saturation, sharpness numbers + a day/night select): the reads,
  states and writes all flow through the shared imaging path, so a slider change
  in HA routes to ONVIF automatically. Hue, anti-flicker, flip/mirror and HDR
  have no ONVIF path in this release and stay hidden for ONVIF-only cameras.
  Requires ONVIF enabled on the camera with valid credentials.

- **Event-type chips only list what the camera can emit**: the recording tab's
  event types used to offer every known detection on every camera. The list is
  now capability-filtered where a definitive signal exists: the per-type
  AI-alarm probe proves which AI detections (person, vehicle, animal, package)
  the firmware actually answers for, and the doorbell type needs a doorbell.
  Types with no reliable capability signal (crying, the perimeter trio,
  motion) always show, as does everything while the camera is offline or has
  no HTTP API, only the disproven is hidden, never the unknown. A note says
  when types were hidden. The verdicts are cached server-side
  (camera-state.json), so the panel renders the filtered list IMMEDIATELY on
  open instead of showing every type and pruning when the camera answers; the
  live probe refreshes the cache, so the list only shifts when the camera's
  answers actually changed (firmware update, camera swapped).

- **Cameras with nothing to record idle at near-zero CPU**: a wired camera
  with nothing consuming its frames used to stream and process video around
  the clock even with nobody watching. Such cameras now hold a control-only
  connection: every sensor, detection push, control and the settings panel
  stay fully live, and the video stream starts the moment someone actually
  watches (sub-second, measured 330 ms from RTSP request to playing, since
  the session is already logged in) and drops again 60 s after the last
  consumer leaves. "Consuming" is judged live from the per-camera switches:
  detection events on, 24/7 on, or a running clip capture each keep the video
  flowing exactly as today, and flipping the last one off lets the camera go
  idle, no restart needed. An explicit `always_on` keeps the old behavior, and
  battery cameras keep their full park (stronger medicine). No configuration
  needed.

- **Camera SD-card playback (preview)**: the Events page grew a labelled
  **Source** switch, *Server* (this server's recorded events) or *SD card*,
  that browses the recordings a camera stored on its own SD card, the
  footage that exists even when this server was down, plus the clips battery
  cameras record locally without ever streaming. Pick a camera and a day
  (days with recordings are offered as chips, read from the camera's own
  calendar), and play or download any recording. Needs the camera's Reolink
  HTTP API (`http_address` / HTTP enabled) and a mounted SD card. Behind it:
  `Search` (calendar + file list) and a gate-free streaming `Download` in the
  HTTP client, and `GET /api/cameras/{name}/sdcard/{days|recordings|download}`.
  Labelled PREVIEW (one notch below beta) deliberately: whether playback works
  at all depends on per-model firmware, see the Video Doorbell WiFi note in
  Fixed below.

- **Detection sensitivity (beta)**: motion sensitivity (1-50, normalized
  across the two firmware dialects, newer `MdAlarm` firmwares carry it
  straight, older `Alarm` tables store it inverted) and per-type AI
  sensitivity (person/vehicle/animal/face/package, 0-100) are now sliders in
  the camera panel and `number` entities in Home Assistant. These tune the
  camera's own thresholds, so its app notifications and this server's event
  recording both follow.

- **HDR and OSD control (beta)**: cameras whose ISP reports an `hdr` field
  get an HDR select in the picture section (plain on/off or off/low/high,
  the camera's own range table decides) and an HA `select`; the on-screen
  display, camera-name and timestamp overlays with their positions, and the
  Reolink watermark, is editable in a new panel section, with the position
  options read from the camera's own range table.

- **Firmware-update check (read-only)**: cameras that answer `CheckFirmware`
  show an "Update" badge in the panel's device bar when Reolink offers newer
  firmware, and Home Assistant gets a diagnostic `binary_sensor` with
  device-class `update`. Nothing is ever installed from here: updating stays
  in the Reolink app; the verdict is cached for hours so panel opens don't
  turn into cloud traffic.

- **The camera settings dialog is draggable and resizable (desktop)**: grab
  the header to move it, the corner grip to resize, so a staged change (OSD,
  picture) can be watched applying on the video *beneath* the modal instead of
  behind it. It stays a modal (only ✕ dismisses), can't leave the screen's
  usable area (dragging and resizing both clamp to an 8 px margin), phones
  keep the fixed sheet, and closing discards the geometry: a reopened dialog
  is always back to the centered default.

- **Digital zoom on the Timeline monitors**: every visible monitor on the
  Timeline page gets the same digital zoom as the live views, mouse-wheel on
  the video zooms around the cursor (the studio's focused monitor included),
  drag pans while zoomed, and each tile carries the familiar side HUD
  (+ / − / 1:1 with a percentage badge). HUD clicks never toggle the studio
  focus, and the studio's thumbnail rail hides the HUD (focus a monitor to
  zoom it, like the snapshot button).

- **SD-card file searches no longer masquerade as "no recordings"**: the file
  search walks the camera's card, on an event-heavy day (doorbells) that
  takes far longer than a config read, and it was tripping the 10-second
  per-command cap; the failure then displayed as an innocent "No recordings
  on the camera's SD card" even though the calendar showed the day as
  recorded. File searches now run uncapped under their own 45-second budget,
  a stream the firmware rejects searching no longer aborts the other one, a
  failed search shows as a retryable error instead of an empty day, and a
  day that parses to zero usable files logs what the camera actually
  answered so unmapped firmware dialects are diagnosable from the log.

- **Camera HTTP reads now budget for the login round-trip**: a config read
  without a live session token pays for a `Login` before the command, and on
  a Wi-Fi camera busy pushing streams (dual-lens Duos especially) the login
  alone can take most of the old 6-second budget, so first reads kept timing
  out, armed the retry backoff, and the panel's HTTP-backed sections went
  missing while the camera's API was actually fine (the "responds too slowly"
  warning at startup). Login-bearing calls now get the roomy 20-second
  budget; calls riding a cached token keep the tight one.

- **Digital zoom on the Events page**: the clip player on the dedicated
  `/events` page now has the same digital zoom as the live views and the event
  pop-up, mouse-wheel or pinch to zoom around the cursor, drag to pan while
  zoomed, double-click for 1:1, with the familiar side HUD (+ / − / 1:1 and a
  percentage badge; hover-revealed on desktop, always available on touch).
- **On-video PTZ pad**: maximizing a PTZ camera (clicking it in the sidebar)
  now shows a small translucent **PTZ** pill in the bottom-right corner of the
  video. Clicking it opens a compact pan/tilt pad, hold an arrow to move,
  release to stop, square to force-stop, without opening the camera's
  settings dialog. The pad is deliberately non-intrusive: ghosted until
  hovered or opened, collapsed back to the pill per camera, and it claims the
  one tile corner no other overlay uses. Cameras without PTZ never show it.

- **On-video camera rail (PTZ + talk)**: maximizing a camera now shows a
  quiet glass pill on the right edge of the video, directly below the zoom
  HUD, the two read as one column of controls. It carries a **PTZ** button
  on pan/tilt cameras (opens a compact hold-to-pan pad that flies out to the
  left, hold an arrow to move, release to stop, square to force-stop) and a
  **mic** button on talk-capable cameras (same two-way talk as the toolbar
  mic, with the red pulse while live). Deliberately non-intrusive: ghosted
  until hovered, opened or talking, collapsed per camera, and clear of every
  other overlay, the earlier corner placement collided with the camera name
  and the resize grip. Cameras with neither feature never show it.

### Changed

- **Fewer syscalls and copies on every stream**: three structural costs in the
  per-frame path are gone. The camera read loop now reads through a 128 KB
  buffer, collapsing the header-sized reads (one recv syscall each, hundreds
  per second per stream, expensive under virtualization) into few large ones.
  An RTSP viewer's video is written one access unit per send instead of one
  RTP packet per send (~700 writes a second per 4K viewer before). And a media
  message's payload is no longer copied and allocated a second time during
  parsing, allocations per streamed byte measured 2.01 before, 1.01 after,
  with frame headers now parsed in place instead of through throwaway arrays.

- **Media decryption is dramatically cheaper on FullAes cameras**: firmwares
  that negotiate full-stream encryption (level 0x12, most current Reolink
  models) AES-encrypt every video byte on the wire, and Neolink.NET decrypted
  it 16 bytes at a time, rebuilding the AES key schedule for every message.
  On an idle 2K camera that alone burned 15-20% of a CPU core with nobody
  watching. Decryption now produces the whole keystream in a single AES pass
  per message (CFB decryption has no serial dependency) with the keyed AES
  cached for the life of the session, and XORs it out a word at a time; the
  frame reader also stopped allocating a string per video frame. Cameras on
  older encryption levels (XML-only AES, BCEncrypt, none) were never paying
  this cost and are unaffected. The selftest proves the fast path
  byte-identical to the reference implementation across every length shape.

### Fixed

- **Applying a camera setting no longer makes its panel section vanish**: after
  "Apply to camera" the panel re-reads every HTTP-API feature in one combined
  sweep, and a camera still busy applying the write (an OSD/watermark change
  re-renders the burned-in overlays; flip/mirror restarts the video pipeline)
  can time out parts of that re-read, which then reported those features as
  absent. The setting had applied fine, but its section disappeared from the
  panel right after. The refresh now keeps the previous reading for any
  feature the re-read couldn't reach instead of dropping the section.

- **The event pop-up no longer goes black on the first zoom while playing**:
  the first zoom promotes the video to its own composited layer, and the frame
  already on screen doesn't reliably land in the new layer. The existing
  repaint nudge (re-presenting the frame with a zero seek) only covered paused
  clips, but a playing clip can sit black too when no fresh frame happens to
  be due (a stalled buffer, a long GOP, the end of the clip). File-backed
  players (the event pop-up and the /events page) now always get the nudge on
  zoom-in; live tiles keep the paused-only rule, since a playing live stream
  repaints on the next arriving frame anyway and a zero seek would jolt it.

- **A 4K camera snapshot no longer disconnects the Home Assistant bridge every
  2 minutes**: the bridge publishes each camera's JPEG snapshot to MQTT
  (base64) for the HA camera entity, and Mosquitto 2.1+ ships a new default
  2 MB `max_packet_size`, it answers a bigger publish by DISCONNECTING the
  client ("oversize packet"), so one high-resolution camera (a dual-lens Duo's
  snapshot easily exceeds 2 MB in base64) cycled the connection every camera
  shares, exactly on the 2-minute snapshot refresh. The client now knows the
  broker's limit (`mqtt.max_packet_size`, default 2 MB to match modern
  Mosquitto) and drops an oversized publish with a one-time warning naming the
  topic and size instead of ever sending it. And so the HA picture keeps
  working on those cameras rather than going stale, the bridge now asks the
  camera itself for a SMALL snapshot: the HTTP API's Snap command scales the
  image at the source (the Baichuan snap already requests the sub stream, but
  dual-lens firmwares ignore that and send the full panorama). Any camera,
  dual-lens, 4K, whatever comes next, now feeds HA a right-sized preview;
  the full-resolution HTTP snapshot endpoint is unaffected. To push large
  images over MQTT anyway, raise `max_packet_size` both on the broker (a
  Mosquitto customize file) and in the neolink `mqtt` config.
- **An unreachable camera HTTP API is now called out, once, with the remedy**:
  when a camera's HTTP port doesn't answer (many models ship with HTTP
  disabled), the features that ride it, picture settings, volume, Wi-Fi
  signal, PTZ presets, scaled snapshots, used to just silently not appear.
  The server now logs one clear warning per outage naming the camera, the
  missing features and the fix (enable HTTP in the Reolink app under
  Settings > Network > Advanced > Port Settings, or set `http_address`), and
  an info line when the API becomes reachable again. The warning waits for
  three consecutive failures, a single timeout during startup, when every
  camera is juggling logins and stream starts at once, is routine, and
  connection-refused errors are now properly treated as "unreachable" for
  the retry backoff instead of surfacing as raw errors. The snapshot fetch
  also gets a roomier timeout (20 s instead of the 6 s meant for small JSON
  reads): it pays for a login plus an image download over the camera's
  Wi-Fi, and the tight cap was cancelling perfectly healthy cameras into
  the full-size fallback. A REJECTED login gets its own
  one-time warning carrying the camera's error text, and pauses retries for
  15 minutes, because Reolink locks the account after a handful of failed
  logins and the old silent 2-minute retry cadence fed that counter forever.
- **Beta builds now self-report `X.Y.Z-beta.<build>`**: each beta push gets a
  unique, identifiable version without consuming stable patch numbers, so
  stable releases increment by exactly one from the previous release.
- **De-flaked the RTP fragmentation self-test**: it filled its test NAL with
  random bytes, which about once in a few thousand runs contained a spurious
  `00 00 01` start code, the packetizer rightly split there and the test's
  byte count came up short. The fill is now deterministic and start-code-free
  (real encoders emulation-prevent start codes inside a NAL).

## 0.9.3

### Fixed

- **MQTT no longer degenerates into a clockwork disconnect loop**: if an MQTT
  send was interrupted after part of the packet was already on the wire, for
  example a publish cancelled by its caller mid-write, the client kept the
  connection open and kept writing. Every subsequent packet then landed at a
  wrong frame boundary, and the broker, after absorbing the garbage for a while,
  killed the session with `oversize packet`: observed against the Home
  Assistant Mosquitto add-on as a disconnect every ~2 minutes, reliably, with
  a clean reconnect each time (state republish on reconnect masked it, so the
  main symptom was log churn and brief entity gaps). Two changes close it for
  good. First, socket writes no longer run under the caller's cancellation at
  all: once a frame starts, it completes, so a camera session winding down (a
  flaky camera reconnecting, a timed-out probe) can never abort a publish
  partway and poison the connection every other camera shares, this was
  triggered in the field by adding one unstable camera to an otherwise healthy
  set. Second, a write that does fail (or stalls for 30 s against a wedged
  broker) closes the socket immediately: the frame boundary is unknowable, so
  the only safe move is a clean reconnect. A self-test drives both rules
  against a stub broker socket.

- **Home Assistant no longer rejects the anti-flicker state on indoor cameras**:
  indoor firmwares (the E1 line among them) report a fourth anti-flicker value,
  `Off`, which the bridge's select entity didn't announce, so every periodic
  state publish made HA log `Invalid option for select....anti_flicker: 'Off'`
  (hundreds of occurrences over a few days). `Off` is now a first-class option
  everywhere: the HA select announces it (and defensively keeps any novel value
  a camera currently reports), the HA command handler accepts it, the web API
  validates it, and the camera panel's anti-flicker dropdown offers it.

## 0.9.0

### New

- **Camera settings show the camera's address**: the identity strip at the top
  of each camera's settings (next to model, firmware, hardware, serial) now
  includes its configured network address (host, or host:port on a non-default
  port). It stays visible even while the camera is offline: that's exactly when
  knowing which IP to go check is useful.
- **Camera settings open instantly**: the panel no longer sits on a single
  "Querying camera…" screen until every capability probe finishes. The parts
  the server already knows, the recording settings and the camera's address,
  render immediately, and the device info and controls (which have to be read
  from the camera) fill in behind a small "Querying the camera…" hint. The
  recording tab is usable while that runs, and even while the camera is offline.
- **Browser alerts, per-camera, per-detection notifications**: the new
  *Alerts* tab in settings (visible to every user) picks which detections pop
  a system notification, camera by camera, person, vehicle, animal, package,
  doorbell, crying, perimeter types, motion. Clicking a notification opens the
  exact clip. Works while the app is open: tab or installed PWA, foreground
  or minimized (nothing arrives once it is fully closed); a per-camera-and-type
  cooldown (default 60 s) keeps a busy driveway from firing twenty times, and
  a page load never replays history as a burst of stale alerts. Preferences
  persist per account (`/api/me/settings/notifications`) and follow you across
  browsers; the notification permission itself is per device. Like two-way
  talk, browsers only allow notifications on HTTPS or localhost. The tab is
  honest about its nature: alerts save instantly (its footer says so, no
  config.json, no restart, and the server Save/Restart buttons never appear
  there), the per-camera picker only shows while alerts are on, and each
  camera is its own card, name on top, its detection chips below, with an
  accent highlight and an "N on" count on cameras that alert.
- **Snapshot endpoint: `GET /api/cameras/{name}/snapshot.jpg`**: a current
  still image straight from the camera's own JPEG snapshot command, for
  notification thumbnails, wall dashboards and scripts. Poll-friendly by
  design: a short per-camera cache (default 5 s, `?maxAge=` tunes it) plus a
  single-flight gate collapse a poll storm into one camera command, and a
  sleeping battery camera is **never woken by a poll**: it serves its last
  frame, honestly labelled via `X-Snapshot-Age` / `X-Snapshot-Stale` headers.
  Cameras without the command (generic RTSP) return 404. Auth works like the
  stream URLs: the RTSP user credentials open it over HTTP Basic, same
  per-camera permitted rules, and they keep working when web-UI accounts are
  on, so `http://user:pass@host:8655/api/cameras/{name}/snapshot.jpg` pairs
  with the rtsp:// URL you already use (a web session or `?token=` works
  too). See "Snapshots over HTTP" in the README.
- **Storage forecast: "fills in ~23 days at the current rate"**: the Monitor's
  DISK FREE card and per-location storage cards now project when each disk runs
  out. Free space is sampled every 15 minutes and persisted in the state dir
  (storage-trend.json), so the trend survives restarts and covers up to a week.
  The projection is the net trend, not the raw write rate, once retention
  deletes as fast as the cameras record, it says "not filling at the current
  rate" instead of inventing a fill date; a fresh install stays quiet for its
  first ~6 hours while it gathers data. `GET /api/storage` carries the same
  numbers (`forecastState`, `forecastDays`).
- **Home Assistant: a sleeping battery camera is no longer "Unavailable"**:
  per-camera availability used to mean "connected right now", so a battery
  camera parked on purpose between viewers dragged every entity, battery
  reading, switches, detection sensors, to Unavailable within a minute of
  each nap. Parked-on-purpose now counts as alive: the device keeps its
  retained readings visible while it dozes, latched detection sensors are
  cleared on the way into the nap (no phantom "Detected" frozen for hours),
  and a new diagnostic **Asleep** sensor says why readings are paused.
  Nothing else moves: a suspended camera still reads offline (deliberate), a
  genuinely unreachable camera still goes Unavailable after the same 45 s
  grace, and mains/TCP cameras are untouched. Detections while asleep still
  need the camera awake: enable `wake_capture` to reconnect the moment the
  camera wakes itself on PIR.
- **The brand dot becomes a padlock when footage encryption is on**: the glowing
  dot next to the NEOLINK.NET logo turns into a padlock in the same accent glow
  whenever the server encrypts footage at rest, so anyone signed in can see at
  a glance that recordings are protected (hover it for the explanation).
- **The encryption key is visible and sanity-checked**: the Recording settings
  tab now reports which key the running server uses, `NEOLINK_SECRET_KEY`
  (environment) or the state dir's `secret.key` with its full path, plus a
  one-way fingerprint (SHA-256 prefix; the key itself is never shown) to match
  against a backup. If the key file sits on the **same disk** as the footage it
  protects, the tab and the startup log warn plainly: a stolen disk would carry
  its own key, move `ui.state_dir` or use `NEOLINK_SECRET_KEY`. An ephemeral
  key (unwritable state dir) is also called out before it can eat footage.
- **Server settings: Save & restart, plus Discard**: with unsaved changes, the
  Restart button becomes *Save & restart*, it writes the staged edits to
  config.json first and only restarts when the save succeeded, and a new
  *Discard* button drops the staged edits, snapping every field back to what
  the file actually says. With nothing staged the buttons behave as before.
  Confirming a restart now shows a clear full-screen **"Restarting the
  server…"** screen instead of the generic "connection lost" flash: it is
  browser-owned (the server stops talking the instant it goes down), waits for
  the server to go down and come back, then reloads the page automatically.
- **Background work is visible to admins**: while the server archives aged
  footage, the live view's sidebar shows a progress card, what is moving
  (camera and day), how much (bytes moved of the total, measured up front) and
  a percentage with a live progress bar, and it disappears when the pass
  completes. It is **pinned just above the account row** (so it never scrolls
  away), **dismissible** per run (the ✕ hides this run; the next run shows
  again), and can be turned off entirely with `ui.show_background_tasks: false`
  (Server settings → General). The strip is a general home for background
  processes admins should know about, fed by a new admin-only `GET /api/background`
  endpoint (open on a no-auth server, like the other admin surfaces), so future
  long-running jobs can report there too.
- **The camera list scrolls on its own**: the sidebar's camera list now scrolls
  in its own container, so the account row (and the background-process strip
  above it) stay pinned at the bottom no matter how many cameras you have,
  previously a long list pushed them off the bottom into the scroll.
- **Footage encryption at rest (beta, opt-in)**: turn on *Server settings →
  Recording → Encrypt footage* (or `"recording": { "encrypt": true }`) and new
  event clips, previews, thumbnails and 24/7 segments are written as chunked
  AES-256-GCM, a stolen disk or copied backup exposes nothing, and tampering
  is detected on read. Playback, timeline seeking and exports are unaffected
  (files decrypt transparently, hardware-accelerated, chunk-by-chunk on
  demand), and plaintext footage from before the switch keeps playing side by
  side, forever. The key is the server secret (NEOLINK_SECRET_KEY or the state
  dir's secret.key): back it up; without it encrypted footage is unrecoverable.
- **Home Assistant reflects camera changes instantly**: changing a camera setting
  in the web UI, detection events, 24/7 recording, suspend, night vision,
  floodlight/spotlight, PIR, siren, privacy, volume, auto-tracking or the picture
  settings, now re-publishes that camera's state to Home Assistant the moment it
  applies, instead of on the bridge's periodic (~20s) refresh. Previously a web-UI
  change could take up to ~20 seconds to show in HA: long enough for an automation
  to act on a stale switch. Changes made from HA already applied immediately; this
  closes the gap for changes made in the web UI, so the two never disagree for long.
- **Continuous (24/7) recording switch in Home Assistant**: the web UI's "Record
  around the clock" toggle is now also a switch on the camera's HA device, so
  around-the-clock recording can be turned on and off from HA and automations. It
  is the same server-side setting the web UI flips, the two stay in sync, and
  the recorder picks up the change at once. Available whenever continuous
  recording runs for the camera (Baichuan or generic RTSP), and, like Suspend, it
  stays usable while the camera is offline or asleep.
- **Detection events switch in Home Assistant**: the "Detection events" master
  toggle from the web UI's camera settings is now also a switch on the camera's
  HA device, so automations can pause and resume event capture (say, stop
  recording clips while someone is home). It is the same server-side setting the
  web UI flips, the two stay in sync, and OFF stops the server recording event
  clips for the camera (and on-demand capture); the camera keeps detecting, so
  the detection binary_sensors still report. Like Suspend, the switch stays
  usable while the camera is offline or asleep.
- **Install the web UI as an app (PWA)**: Chrome/Edge offer an install icon in
  the address bar, iOS Safari has *Share → Add to Home Screen*, macOS Safari
  *File → Add to Dock*. The installed app is the same server-rendered UI in its
  own window with the Neolink icon, nothing is cached, so it is always exactly
  as current as the server. When the server is unreachable a branded screen
  takes the place of the browser error page and reconnects automatically.
  Installing needs a secure context (HTTPS or `localhost`); on plain
  `http://lan-ip` the UI works as before, browsers just hide the install option.
- **Wake-capture for battery cameras (opt-in)**: a sleep-friendly battery camera
  normally only connects when a viewer opens its stream, so motion events while
  nobody is watching are missed. `"wake_capture": true` keeps a cheap liveness
  poll running while the camera sleeps and connects the instant it wakes itself
  (motion), captures the event, then lets it sleep again, catching events without
  holding the camera awake like `always_on`. The poll can't reach a sleeping
  camera (radio off), so it costs no battery and is silent in the log. Default off
  (unchanged park-until-viewer behavior); no effect with `always_on` or on
  non-battery cameras.
- **Baichuan-over-UDP transport for battery-only cameras (beta, opt-in)**:
  some battery models (parts of the Argus line) never listen on TCP, they speak
  Baichuan over UDP, so they could never connect. Setting a camera's `uid`
  (Reolink app → device info, or the sticker) and `"udp": true` connects it over
  UDP instead: a discovery handshake followed by a reliable ordered-datagram layer
  (sequencing, acks, retransmission, heartbeats) beneath the identical BC framing,
  so video, events, battery and controls all work exactly as on the TCP path. The
  default is unchanged TCP; the UDP path runs only when `"udp": true` is set. The
  camera must still be awake and reachable by `address` on the LAN: UDP can't wake
  a sleeping camera (pair with `wake_capture` to catch its self-wakes). UDP
  cameras carry a **UDP BETA badge** in the sidebar and on their settings panel,
  so it's always clear which transport a camera runs on. Validated on real
  hardware (Argus Eco Pro) thanks to Rihan9's patient testing and log captures
  across many beta rounds (issue #39).
- **Studio layout for the timeline (opt-in)**: a Studio toggle in the timeline
  toolbar switches the page to a video-editor arrangement, the camera monitors
  fill the top of the screen and the editing desk (transport controls, camera
  chips and the tracks) docks at the bottom, like Premiere or Resolve. Clicking
  a monitor promotes it to the program monitor with the other cameras in a
  thumbnail rail; clicking it again restores the equal grid. The classic layout
  stays the default and is unchanged. The choice is per user: saved to the
  signed-in account, so it follows you across browsers and devices, with
  localStorage as the signed-out fallback.
- **Frame snapshots on the timeline**: every timeline tile gains a camera
  button, and the `S` key targets the focused monitor (or a lone camera),
  that saves the frame under the cursor as a PNG named after the camera, date
  and time.
- **Per-page account settings in the API**: `GET/PUT /api/me/settings/{page}`
  stores an independent settings blob per page for the signed-in user (the
  timeline uses `timeline`), so pages never overwrite each other's state. The
  existing `/api/me/settings` blob is untouched.
- **Footage export from the timeline**: an Export button in the timeline toolbar
  downloads a chosen period of one camera's day, up to the full 24 hours
  (`GET /api/recordings/{camera}/{date}/export?from=HH:mm:ss&to=HH:mm:ss`
  `[&format=mp4]`). Two formats, both lossless and re-encode-free:
  - **Single MP4** (the default when possible): the segments' sample tables are
    merged and the media bytes stream-copied into one fast-start file with an
    exact Content-Length (real download progress). The file is trimmed to the
    requested range: it begins at the nearest keyframe at or before the From
    time (at most one GOP early, a few seconds) and ends at To. Coverage gaps
    become hard cuts, like any NVR export. Old fragmented recordings combine
    transparently via the virtual classic index. A range whose stream
    configuration changes mid-way (record stream switched, so resolution/codec
    differ) can't share one container: the dialog says why and offers the zip
    instead.
  - **Zip of segments**: the original files as-is (whole segments, so coverage
    can start a few minutes early), each named by its start time and playable on
    its own, streamed with store-level compression.
  The dialog pre-fills the zoomed-in window, shows size (and footage duration
  for the MP4) before the download starts (`&estimate=1`), and warns above 2 GB.
  The segment still being written is excluded until it closes, and one export
  runs at a time so bulk reads never crowd out the recorders.

- **Delete events in bulk from the Events page**: a Select button turns on
  checkboxes (with select-all); pick any number of events and Delete asks the
  server for an exact summary first, how many, roughly how much disk it frees,
  a per-camera breakdown and the time span, then removes the events and every
  file they own (clip, thumbnail, preview) on confirmation. Events still being
  recorded are kept and called out; empty day folders are pruned afterward.
  Deletion is admin-only once web-UI accounts exist
  (`POST /api/events/delete {ids[], estimate}`; `?estimate` returns the summary
  without deleting).
- **Sidebar cameras can be reordered**: drag a camera card onto another and it
  lands in front of it (an insertion line shows where; a drop zone at the list's
  end moves a camera last). The order is saved with the rest of the view, per
  account when signed in, and it drives every camera list the live view shows:
  the sidebar, the review-strip camera filters and the tile right-click picker.
  Dragging a card onto a tile still shows the camera there, exactly as before;
  newly added cameras append at the end until placed.
- **Timeline zoom is discoverable**: a quiet hint under the lanes, "Scroll or
  pinch here to zoom into the day", points out the timeline's best trick; it
  disappears the moment you are zoomed in.
- **Crying-sound detection is a first-class event type**: indoor cameras (E1
  series and friends) that listen for crying push a `cry` AI type; it now maps
  to a proper "crying" label: its own icon and color on the Events page,
  review strip and timeline, a chip in the per-camera detection filter, and a
  Home Assistant `Crying` binary sensor (device class `sound`) alongside the
  other detections. Crying records by default when the filter is untouched:
  it is audio-only, so no other detection type would catch the moment (turn
  the detector itself on or off in the Reolink app; previously these pushes
  were kept only as a raw label and the default filter dropped them).
- **The timeline is resizable**: a divider on the boundary between the monitors
  and the tracks, below them in the classic view, above the docked desk in
  Studio, drags to trade height between the two, in both layouts and on touch.
  The tracks share out whatever height the board is given, so pulling it open
  makes the lanes themselves thicker (easier to read, easier to hit) rather than
  adding empty space; the footage blocks and event marks scale with them. A
  board dragged shorter than its tracks scrolls instead of squashing them.
  Double-click the divider for the layout's default height. The size is saved
  per layout (the two want very different ones) and per user, to the account
  when signed in, so it follows you across browsers. In Studio with a focused
  monitor, a second, vertical divider between the program monitor and the
  thumbnail rail drags the same way to trade width between the two (and
  double-clicks back to the default rail width); it is saved and restored with
  the rest.

### Fixed

- **Zooming a paused clip no longer blacks out the video**: digitally zooming
  in the event pop-up (or any zoom surface) while the video was paused could
  show black until the mouse was dragged over it, applying the first zoom
  promotes the video to its own compositor layer, and with no new frames
  arriving the last frame never landed in it. Zoomable surfaces now keep their
  video pre-composited (`will-change: transform`), and the current frame is
  re-presented once on zoom-in as a belt-and-braces repaint.
- **Watching only the sub stream no longer reads as "camera offline"**: the
  camera's online state, Home Assistant availability, camera controls, and the
  motion/status listeners were all bound to the MAIN stream's connection, so a
  viewer watching only the sub stream had live video playing while the sidebar
  showed OFFLINE, HA marked everything Unavailable, and detections went
  unheard. The camera is one device: it now reads online when ANY of its
  sessions is live, commands ride whichever session exists (primary preferred),
  battery/siren/privacy readings come from any session, and every stream
  service listens for detection pushes and may forward them, cameras deliver
  alarm pushes on one OR all of their sessions depending on firmware, so no
  single session can be trusted to hear everything. Cross-session duplicates
  (copies of one event arriving within milliseconds on two connections) are
  suppressed by a short identical-push window, so a doorbell press still rings
  automations exactly once.
- **Wake-capture no longer keeps the battery camera awake**: parking and
  probing immediately was a self-defeating loop, the just-released camera
  (or one whose other stream was still viewed) answered the first probe, was
  treated as "woke itself", and got reconnected 50 ms after "disconnecting so
  the battery camera can sleep"; the probes themselves also reset the
  camera's doze timer. The trigger is now the **sleep→wake edge**: after
  parking there is a probe-free settle window (90 s) so the camera can doze
  off, then sparse probes (30 s) until it is seen asleep once, and only a
  probe answered AFTER that counts as "the camera woke itself" (PIR/motion)
  and connects to catch the event. A viewer opening the stream still connects
  immediately at any point.
- **The sidebar battery icon now shows the level**: it was a fixed empty
  outline no matter the charge; the body now fills in proportion to the
  percentage (a bolt still replaces it while charging).
- **Day/night mode switches stop nagging the log**: cameras announce every
  IR day↔night flip with a `DayNightEventList` push on the motion channel. The
  server treated any non-alarm push as an unmapped event and logged it at INF
  with a "please report if this coincides with a doorbell press" note, so a
  camera that switched to night mode each evening produced a scary-looking line
  that had nothing to do with doorbells. Day/night pushes are now recognized as
  benign housekeeping and kept at Debug; the report note is reserved for pushes
  that are genuinely unmapped.
- **Timeline Studio: focusing the only camera no longer leaves dead space**:
  with a single camera loaded, clicking its monitor used to switch to the
  program-monitor-plus-thumbnail-rail layout anyway, shoving the lone monitor
  to the left with an empty rail column on the right. Focus now needs at least
  two monitors (there is nothing to promote a lone camera against), so a single
  camera just fills the whole area; the multi-camera focus behavior is unchanged.
- **The timeline's "catching up" pill no longer reflows the toolbar**: it used
  to appear and disappear from the layout, shoving the clock and export
  controls onto another line at some window widths and snapping them back
  moments later. Its space is now always reserved; only its visibility changes,
  so the toolbar never jumps.
- **UDP battery cameras no longer drop every ~8 seconds**: the camera runs one
  UDP session per connect-hello it answers, and the handshake retransmits its
  hello (two ports, every 500 ms) until the camera wakes, so the camera can end
  up with duplicate sessions for the same client, all sharing one socket. The
  duplicates never carry traffic, so the camera starves them out and sends
  their `D2C_DISC` death notices to that shared socket, and Neolink.NET
  honored *any* `D2C_DISC`, tearing down its healthy stream on a duplicate's
  paperwork, reliably ~8.5 s in (the duplicate's ~3×3 s retry budget). A
  disconnect now only closes the session it is addressed to (matching `did`);
  a foreign one is logged and ignored, and a duplicate session the camera
  re-offers mid-stream (`D2C_C_R` with another `did`) is released immediately
  with a polite `C2D_DISC` so the camera stops nursing it. Hardening from the
  same investigation rides along: acks at the official client's 10 ms cadence,
  every discovery-layer packet under the handshake's transaction id, the first
  heartbeat sent immediately on connect, and the wake-capture liveness probe
  releasing the session it opens instead of leaving it half-open. The
  disconnect diagnostic now records each control message's session id and
  arrival time, so any remaining close is attributable at a glance.
- **UDP battery cameras: the camera's own keepalive is now ANSWERED**: the
  actual root cause of the stubborn 8-second on / 4-second off cycle that
  survived every transport fix above. The field diagnostics finally showed it:
  the camera periodically asks a BC-layer keepalive question (message 234,
  "UDP keep alive") over the data channel, and expects the client to echo it
  back with response 200. Neolink.NET treated it as an unknown push and
  dropped it, so battery firmware concluded the client was dead and recycled
  the session with a clean `D2C_DISC` after ~8.5 s: media and acks flowing
  the whole time. Every message 234 is now answered immediately; the
  disconnect diagnostic counts keepalives received/answered so the exchange
  is visible in the logs. Field testing then showed a second, longer timer:
  with all keepalives answered the camera still recycled an "idle" client
  after ~1-2 minutes, because we never ASKED it anything after login. The
  official client pings the camera (message 93) every 5 seconds; UDP
  sessions now do the same: the request itself is the "a human is here"
  signal, so firmware that never answers pings is tolerated.
- **Timeline lanes no longer trail behind "now" on some filesystems**: the day
  listing derived every segment's duration from the file's mtime, but an OPEN
  file's directory mtime is stale on NTFS (updated lazily on close) and on
  FUSE/network mounts (attribute caches), so a recording camera's lane could
  sit minutes behind the clock and look like recording had stopped, then jump
  forward when the segment closed. High-bitrate cameras were hit worst: their
  big segments stay open the longest between rolls. The recorder now reports
  the segment it is writing (file, day, real media seconds) from its own
  memory; the day listing overlays that as `live: true` (appending the file if
  directory enumeration missed it), and the timeline extends a live lane to
  "now" whenever the server says so, with the old mtime heuristic kept as the
  fallback for older servers. Also, a just-opened live segment no longer
  borrows the typical-length guess, which could briefly project its lane into
  the future.

## 0.8.9

### New

- **RTSP audio backchannel (two-way talk for go2rtc / Home Assistant)**: cameras
  with a speaker now expose an ONVIF Profile-T audio backchannel on their existing
  RTSP mount, so go2rtc, Home Assistant's WebRTC Camera and other ONVIF-aware
  clients can talk through the camera without the Neolink.NET web UI. A client that
  sends `Require: www.onvif.org/ver20/backchannel` on DESCRIBE is offered an extra
  sendonly µ-law (PCMU/8000) track; the G.711 audio it streams during PLAY is
  depacketized, decoded and fed to the same talk pipeline the push-to-talk button
  uses (resampled and ADPCM-encoded to the camera). It is gated on two-way talk
  being enabled (`ui.talk = true`) and on the camera actually having a speaker, and
  plain players (VLC, ffmpeg, browsers) are untouched: the extra track only
  appears when a client explicitly asks for it.
- **Spotlight brightness for white-LED cameras**: cameras with a white spotlight
  that don't answer the Baichuan floodlight command (Lumus, Elite) now expose it
  over the Reolink HTTP API. The LIGHTS panel gains a Spotlight on/off toggle and a
  brightness slider that appears only while it is on; on/off still works on cameras
  whose HTTP is closed (it rides the Baichuan light state). The HTTP endpoint is
  derived from the camera's IP when `http_address` isn't set, a capability probe
  plus the ledCtrl spotlight bit gate the control so status-LED-only models (E1
  Pro) and the doorbell are excluded, and a read-modify-write preserves the
  camera's lighting schedule and AI-detect config.
- **Home Assistant sidebar (ingress)**: the add-on now supports HA ingress, so the
  web UI shows up in the Home Assistant sidebar and is served through the
  Supervisor's authenticated proxy, no exposed port needed. The UI reads the
  `X-Ingress-Path` header to render under HA's per-session sub-path (dynamic
  `<base href>`, so assets, the Blazor connection and the API all resolve inside the
  proxy). Direct access on 8655 and the "Open Web UI" button still work. Set
  `panel_admin: false` in the add-on options to show the sidebar entry to non-admin
  users too.
- **Privacy mode leaves beta**: the privacy-mode control drops its BETA tag in the
  camera panel and the README now that it has proven itself.
- **Camera controls over the Reolink HTTP API (beta)**: building on the HTTP client
  the spotlight work introduced, the camera panel gains a set of BETA-tagged
  controls, discovered per camera (a camera that rejects a query simply doesn't
  show that section):
  - **Picture**: brightness/contrast/saturation/hue/sharpness sliders (0-255, 128
    neutral), day/night mode, anti-flicker, and flip / mirror, finally a way to
    turn an upside-down camera's image around without the Reolink app.
  - **Speaker volume**: one 0-100 slider that governs sirens, alerts and two-way
    talk loudness. Also exposed to Home Assistant as a number entity.
  - **PTZ presets**: saved positions appear as buttons in the PAN/TILT section
    (click to move there), with a "save current" box that names the camera's
    current position. Home Assistant gets a PTZ-preset select for automations
    ("point at the driveway when the doorbell rings").
  - **Auto-tracking**: an on/off toggle for cameras that follow detected subjects,
    also a Home Assistant switch. Gated on the camera's GetAbility table
    (`supportAITrack`), never on config fields alone: firmwares include an
    `aiTrack` field on models without the feature.
  - **Doorbell quick reply**: pick one of the doorbell's pre-recorded messages and
    play it through its speaker, from the panel or from Home Assistant (a "Play
    quick reply" select on the doorbell's device). The auto-reply (default message)
    remains settable via the REST API (`POST .../autoreply`) but has no UI.
  - **Doorbell light + adjustable IR brightness**: the doorbell-light toggle appears
    only on real doorbells (Support `doorbellVersion`, not just a `doorbellLightState`
    field, some non-doorbells report one anyway); the IR-brightness slider appears
    on cameras whose LED state carries it (e.g. the Elite). Both live in LIGHTS.
  - **Device extras**: Wi-Fi signal and SD-card usage (free/total, mount state) in
    the DEVICE card.
  All device writes are read-modify-write (the camera's own config rides along
  untouched) and stage in the panel until "Apply to camera". A camera whose HTTP
  port is unreachable is backed off for 60s so panel opens stay fast.
  Every one of these controls is also exposed to Home Assistant over MQTT, per
  camera capability: a Spotlight light (on/off + brightness) for white-LED cameras,
  IR-brightness and picture-setting entities (config category), a doorbell-light
  switch and a "play quick reply" select on doorbells, alongside the volume number,
  auto-tracking switch and PTZ-preset select. Entities a camera doesn't qualify for
  are actively cleared from the broker, so nothing stale lingers in HA.
- **Server settings redesigned**: the sidebar gear now opens the full Server
  settings dialog directly (the old inline mini-form is gone). The dialog keeps a
  fixed height, switching tabs no longer resizes it, and gains two tabs: a
  **Users** tab embedding account management (the separate users dialog is
  retired), and a **Connection** tab holding this browser's client-side settings,
  the server API URL and the legacy control username/password, each with a
  plain-language explanation of when (rarely) they're needed. Non-admins and
  open installs see just the Connection tab.
- **Camera panel reorganised**: the camera dialog was getting crowded, so the
  device identity (model, firmware, hardware, serial, Wi-Fi, SD card) is now a
  compact strip pinned under the title, always visible while the rest scrolls,
  and the content splits into two tabs: **Camera settings** (all device controls,
  groupings kept, with an unsaved-changes dot on the tab) and **Recording** (the
  server-side recording settings). The dialog holds a fixed height too, so tab
  switches don't jump.
- **Suspend a camera in Neolink.NET (beta)**: a per-camera switch that stops Neolink.NET
  from connecting to the camera at all, so it can't be viewed or recorded here,
  without editing the config or restarting. It drops Neolink.NET's connection and holds
  it closed; downstream (live view, event and 24/7 recording, HA entities) goes
  quiet naturally, and the setting persists across restarts. The camera itself is
  untouched: its own SD-card / cloud recording and any other system pulling its
  stream directly keep working, so it is not a privacy guarantee, the UI says so.
  Works on Reolink and generic RTSP cameras alike, appears as a "Suspend" switch in
  Home Assistant (with bridge-only availability so it stays usable while the camera
  is intentionally offline), and suppresses the camera-offline email alert while
  suspended. Writing is admin-only once accounts exist (it stops recording, a
  server-side change).
- **Panel feedback as toasts**: the camera panel's action feedback now shows as a
  toast at the panel's bottom edge, green for applied, red for rejected (with the
  camera's own error text), and dismisses itself after 5 seconds.
- **Camera management in the web UI (beta)**: Server settings gains a Cameras tab
  where admins add, edit and delete cameras, Reolink (address/username/password,
  optional HTTP address and NVR channel) and generic RTSP (rtsp:// URLs) alike,
  without touching config.json by hand. Every field validates live (host/port
  syntax, rtsp:// URLs, duplicate names, characters that would break recording
  paths), and a **Test connection** button does a real check before saving: a full
  Baichuan connect + login for Reolink cameras (reporting the camera's resolution
  on success and its actual error on failure), an RTSP OPTIONS round-trip for
  generic ones. Passwords are write-only: never sent to the browser (a stored one
  shows as a placeholder; blank keeps it), and RTSP URL passwords are masked in
  transit the same way. Saves go through the same validated, atomic config.json
  write as the rest of the settings (a .bak of the previous version is kept), and
  the panel prompts for the restart that applies them.

### Fixed

- **A source gap now closes the open 24/7 segment (correct timeline placement)**:
  when a camera stopped delivering frames with a segment file open, suspended,
  offline, or asleep, the recorder used to keep the file open and glue the
  resumed footage into it. The writer clamps large timestamp jumps, so the whole
  gap got time-compressed into one segment and everything after it played at the
  wrong position on the timeline. The recorder now finalizes the open segment
  after 15 seconds of silence (bounded and playable at its true end time) and
  starts a fresh segment when frames return, leaving a real gap with no footage:
  exactly like a camera that was off. Event recording's pre-roll buffer is
  cleared across such gaps too, so the first event after a resume can't start
  with stale pre-gap frames.
- **Timeline: gaps play as gaps**: the day view used to guess every segment
  file's length from the typical roll interval, so a segment cut short (the
  camera was suspended or went offline mid-segment) claimed lane minutes it
  doesn't have, the cursor was sent past the end of the real media, the player
  could never catch up, and the whole timeline slowed to a crawl ("catching
  up…") over footage that doesn't exist. The segment listing now reports each
  file's actual length (from its close time), lanes size their coverage with it,
  the gap is genuinely blank, with "no footage" on that camera's tile while
  the others play on at full speed, and the player treats a cursor beyond a
  file's media as exhausted rather than lagging, so one short file can never
  hold the other cameras hostage. While viewing today, the lanes also refresh
  themselves once a minute, so recording that starts after the page loaded,
  a resumed camera, most visibly, shows up without a reload; and the live
  edge is capped at "now" instead of projecting a whole segment length ahead,
  which had made cameras with different roll intervals (a high-bitrate camera
  rolls on the size cap every few minutes, others on the timer) look like they
  held unequal footage when they were equal.
- **Recording settings are admin-gated**: the per-camera recording switches
  (retention, schedules, event types, archive routing) persist server-side, but
  any signed-in user could change them. Once accounts exist, the API now requires
  an admin (reads stay open), and the panel shows the section read-only to
  non-admins. Installs without accounts behave as before. Every other
  server-writing endpoint was audited: `/api/admin/*` and `/api/users` were
  already admin-only, and `/api/me/settings` is per-user by design.
- **Privacy mode no longer flaps the camera offline**: on cameras that go fully dark
  in privacy mode (E1 Pro and similar), the absence of video was mistaken for a
  stalled stream, so Neolink.NET reconnected every ~15s, flapping the status between
  online and offline and, worse, marking the camera (and every entity, including the
  privacy switch itself) Unavailable in Home Assistant, which made turning privacy
  back off unreliable. When privacy mode is on, the missing video is now treated as
  expected: the connection is held open, the camera stays online, and control stays
  available. A genuine disconnect (a socket error, not just silence) still reconnects,
  and because some cameras (the E1 Pro) actively *close* the idle connection every
  ~30s while dark instead of just going quiet, a short grace period on the Home
  Assistant availability keeps every entity Available across those brief reconnects,
  including the moment privacy switches back off, rather than flapping the whole
  camera Unavailable and back. The reconnect churn while dark is now announced once
  as a warning, with the per-reconnect chatter dropped to debug, so the log stays
  readable during a long privacy session.
  The camera-settings panel also now reflects privacy mode correctly: it reads the
  same pushed state the tile does, instead of a live query the camera stops answering
  while it is dark (which made the panel show "off" during an active privacy session).
- **Events mark as reviewed on open**: a clip now counts as reviewed the moment you
  open it, not when you close or advance past it (close/advance stay as a fallback).
- **Home Assistant entity accuracy**: Vehicle and Animal detections get proper
  icons (car, paw) instead of the generic motion glyph; the floodlight light entity
  is announced only for cameras with a real floodlight (not a bare status LED, so
  the E1 Pro no longer shows a phantom light); and cameras that don't support a
  floodlight or privacy mode now clear any discovery config an earlier,
  over-detecting build left behind, so stale switches and lights drop out of HA.
- **Mobile polish**: selecting a stream or the settings gear closes the sidebar
  drawer, the event-preview and camera-settings modals are vertically centered
  instead of anchored to the bottom, and the scheduled-capture summary wraps
  instead of being clipped.

## 0.8.8

### New

- **Email notifications for critical alerts (opt-in)**: configure one recipient
  and your SMTP server under Server settings → Notifications, and Neolink emails
  you when a recording drive fills up, the server is sustainedly overloaded, a
  camera goes offline past its (per-camera) threshold, or recording fails to
  write to disk, each with a "resolved" follow-up and de-duplication so you get
  one email per incident, not a flood. Storage-full alerts are on by default; the
  noisier ones start off so you opt into each. STARTTLS (587) and SSL/TLS (465)
  are both supported via a dependency-free SMTP client, and the whole subsystem
  runs isolated on its own task, swallowing every error so a misconfigured mail
  server can never affect recording, streaming or MQTT. The SMTP password is
  encrypted at rest (AES-256-GCM; key from an owner-only `secret.key` in the
  state dir or the `NEOLINK_SECRET_KEY` env var), write-only in the UI, and never
  returned by the API.
- **Redesigned Server settings**: the panel is organised into tabs, General,
  Recording, Home Assistant and Notifications, and is wider and responsive. Every
  tab shows a live unsaved-change signal (the changed field is highlighted, with a
  header badge and a footer note) so a pending edit is never missed, and the
  notifier save/test buttons stay pinned in the footer no matter how long the
  per-camera list gets. The notification address fields are validated as you type,
  the Record stream setting is a dropdown instead of free text, and the panel only
  closes via its ✕: a stray click or Esc no longer discards staged edits.
- **Frictionless first run**: if the configured `config.json` doesn't exist yet,
  Neolink now writes a commented starter config and boots straight to the web UI
  instead of exiting. A fresh install (Docker, Unraid, Portainer) comes up with
  an empty camera wall and a "add cameras to config.json" hint rather than
  crash-looping on a missing file: you edit the config to add cameras and
  restart. A configuration with zero cameras is no longer a fatal error, just a
  logged warning.
- **Unraid Community Applications template** ([`unraid/`](unraid/)): a ready
  template plus icon so Neolink.NET can be installed from the Unraid app store
  (or added today via a template-repository URL).
- **Beta channel**: pushes to the `beta` branch publish
  `ghcr.io/borexola/neolink.net:beta`, a rolling pre-release image users can opt
  into to test new features without affecting the stable `latest`/release tags.
- **Storage in Home Assistant**: the Neolink.NET Server MQTT device gains
  per-tier free/used sensors (main always; clips/archive only when those tiers
  are configured, no phantom sensors, and removing a tier clears its sensors
  from HA) plus a **Storage full** `problem` binary_sensor that turns ON when a
  recording drive runs out of space, so an automation can notify even with the
  web UI closed.
- **Startup warning for mis-mounted tiers**: the server logs a warning when
  separately-configured storage tiers report identical capacity, the signature
  of a Docker bind mount that never attached to its drive and fell back to the
  container's root filesystem.

### Fixed

- **Stale "Siren (Press)" button in Home Assistant**: an early build exposed the
  siren as a momentary MQTT button; it has been a latched switch for a while, but
  the old retained discovery config lingered so HA kept showing a dead button.
  The bridge now deletes it on connect. Neolink publishes exactly a **Siren**
  switch (works) and a read-only **Siren sounding** sensor.
- **Privacy mode over-detected** on cameras that advertise `<sleep>` in DeviceInfo
  but don't actually support it (e.g. the RLC "Elite" WiFi line). Detection now
  also requires the channel's `remoteAbility` support flag, mirroring reolink_aio
  (the library Home Assistant ships).

## 0.8.7

### New

- **Tiered storage**: all optional, zero config changes required; a plain
  `recording.path` install behaves exactly as before:
  - **Fast clips tier** (`"clips_path"`): point it at an SSD and new event
    clips are written there for fast review, while continuous 24/7 footage
    stays on the main volume. Existing footage is found on both.
  - **Archive tier** (`"archive_path"`, BETA): with it configured, every camera's
    RECORDING settings gain **Archive event clips** and **Archive continuous
    footage** switches (both off by default). Retention stays the single
    clock: when an enabled type's retention expires, its footage is **moved**
    to the archive instead of deleted, e.g. "Keep event clips: 30" moves
    clips to the archive on day 30. One per-camera knob sets how long the
    archive keeps footage (blank = forever). Events, the timeline and
    continuous playback read archived footage transparently. Deletion from
    the archive keeps honoring the configured window even if archiving is
    later switched off. Use a separate drive for the archive, in Docker,
    map a second volume (e.g. `-v /mnt/bigdisk:/archive`), and map a volume
    for EVERY tier path you configure: an unmapped container path is created
    in the container's writable layer, where footage survives restarts but
    is destroyed with the container. On the Home Assistant add-on, point the
    paths at a NAS share under `/share` or `/media` instead, no mapping
    needed.
  - **Capacity watch**: at 90% used on any configured location the web UI
    shows an amber warning banner (dismissible for the session); when a
    location runs out of space, recording to it halts cleanly with a red
    banner (no partial files, one log line per transition) and resumes
    automatically once space is freed. New `GET /api/storage` reports every
    location; with split storage configured the Monitor page shows a live
    STORAGE section with per-location free space and warn/full states.

### Changed

- **Event playback speed is now a sticky preference**: pick 2× (or any speed)
  in the event player and every event you open afterwards, on the Events
  page or in the live view's popup, starts at that speed. Persisted in the
  browser, shared between both players; the timeline already remembered its
  speed the same way.
- **Camera settings panel redesign**: the dialog is now roomier
  (~1080 px on desktop) with the section cards flowing into two columns,
  each marked with a small icon; cards keep their grouping and collapse to
  the familiar single column on tablets and phones. Archiving controls sit
  under an ARCHIVE sub-heading flagged BETA.
- **RECORDING card restructured around a footage-lifecycle strip**: the card
  is grouped into EVENTS / CONTINUOUS (24/7) / ARCHIVE blocks, the archive's
  purpose is explained up-front (before anything is switched on), and a live
  FOOTAGE LIFECYCLE strip at the bottom traces each recording type through
  colored stages, e.g. "30 days on this server → archive · forever": built
  from the settings as currently toggled, so flipping a switch shows exactly
  what it changes.

### Fixed

- Disk-write failures can no longer take the service down. The clip writer's
  final buffer flush runs on a raw thread: a volume that filled or vanished
  mid-clip could crash the whole process there; it now logs and marks the
  clip faulted instead. A dead clips volume no longer kills a detection
  event either (the event still registers and reaches Home Assistant,
  metadata-only), and settings/event-metadata persistence failures of any
  kind log a warning instead of bubbling up.

### Compatibility

- Existing `settings.json` files without the new per-camera archive fields
  load unchanged (archiving simply stays off), and servers without
  `archive_path` reject attempts to enable archiving with a clear message.

## 0.8.6

### New

- **Stream settings expose the camera's full encode tables**: each stream now
  offers its complete framerate and bitrate menus per resolution (e.g. up to
  8192 kbps on a 5K main stream) instead of one preset per resolution, and the
  menus preselect the camera's *current* values, read live over its HTTP API
  (new `GET /api/cameras/{name}/settings/stream`). Changes stage per stream;
  a bitrate/framerate-only change warns about the brief stream restart, while
  a resolution change keeps the stronger some-cameras-reboot warning.

- **More camera controls** (each appears only on cameras that support it,
  wire formats follow the reference Rust neolink):
  - **Optical zoom & focus sliders** in the camera panel: absolute position
    with the lens's real range; focus is there for the rare manual override.
  - **Manual siren, on until you stop it**: a confirm-gated control in the
    panel that latches the siren (manual mode, as the Reolink app does) and
    shows a **Stop siren** button while it sounds; one-shot bursts remain
    available through the API. Home Assistant gets a **Siren switch** whose
    state follows the camera's own siren pushes (the old status sensor is
    renamed "Siren sounding").
  - **Privacy mode (read/write, BETA)**: cameras that support it (the app's
    "sleep": lens dark, no video, no detections; E1/E-series, battery doorbell,
    Go PT) get a confirm-gated toggle in the panel, a
    `GET/POST /api/cameras/{name}/privacy` endpoint and a **Privacy mode
    switch** in Home Assistant, state-tracked from the camera's pushes.
    Support is detected from the login DeviceInfo's `<sleep>` advertisement:
    unsupported models answer the state query but ignore writes, so the query
    alone is not trusted. Wire format (read msg 574, write msg 575) follows
    Home Assistant's reolink library. And when a camera is darkened, from
    here or from the Reolink app, the live view says so: tiles show an opaque
    "🔒 privacy mode" cover (it also hides the frozen last frame the player
    would otherwise keep showing), and the sidebar carries a "private" badge
    (state from the camera's own pushes, self-healing the moment video flows
    again).
  - **Floodlight behavior**: brightness and the "turn on with motion at
    night" switch, staged and applied like other device settings (the on/off
    toggle stays under LIGHTS). Unknown camera fields are preserved verbatim
    on write.
- **Monitor page upgrades**:
  - **Recordings get their own card** (size on disk + share of the volume) and
    their own chart, instead of hiding in the DISK FREE footnote.
  - **History now covers 24 hours**, full 2-second detail for the last hour,
    one-minute averages beyond (≈160 KB of memory, so it's effectively free),
    with new **6h and 24h** window buttons.
  - **The camera health cards obey the selected window**: uptime %, grade,
    outage counts and the timeline ribbon are all computed over the window you
    picked, not a fixed 24 h.

### Changed

- **Event playback fast-forwards the full-quality recording**: speeds above 1×
  now stay on the main-stream clip (audio is muted during fast-forward, the
  same trick that lets the timeline run high-res footage at speed, and comes
  back at 1×). A **16×** step was added, and when the low-res sub-stream twin
  exists an **HD/SD** toggle lets you drop quality on purpose (the choice is
  remembered). Previously anything above 1× silently switched to the low-res
  preview.
- **The event pop-up only closes on ✕**: Esc and clicks outside no longer
  dismiss it, closing marks the event reviewed, so an accidental tap must not
  count as "seen it".
- **Camera settings stage before they apply**: device settings in the camera
  panel (stream profile, night vision, status LED, PIR) no longer fire at the
  camera on every click. Edits collect as *pending*, amber-marked, with an
  Apply / Discard bar pinned to the panel's bottom, and nothing is sent until
  **Apply to camera**. Disruptive changes are called out up front: a profile
  write warns that the stream restarts, and a **resolution change warns that
  some cameras reboot**. Quick settings are applied before the disruptive one,
  and anything that fails stays staged for retry.

## 0.8.5

### New

- **Dedicated Events page (`/events`)**, recent detection events now have their
  own full page instead of only a pop-up, built for the phone-notification flow:
  a Home Assistant "motion detected" push can deep-link straight to
  **`/events/{camera}`**, which pre-filters to that camera and opens its newest
  clip on arrival, one tap from the alert to the footage. A recent-events list
  (thumbnails, camera, time, filters for camera / day / unreviewed) sits beside
  the player on desktop and stacks on phones. Every event and the header carry a
  one-tap **Go live** jump to that camera's feed, and an Events ⇄ Live toggle
  switches between reviewing and watching. The old pop-up is replaced; the live
  view's ambient event strip is unchanged.

- **Timeline calendar date-picker**: the date now opens a month calendar with
  **days that hold footage highlighted** (a dot under the number), so you can
  see at a glance which days have recordings and jump straight to one, no more
  clicking through empty days. Month navigation, a Today shortcut, and future
  days disabled. Backed by a new `GET /api/events/days` endpoint.

- **Deep link to one exact event**: `/events?event={id}` opens the Events page
  with that clip already selected and playing, even for events older than the
  recent list (the page jumps to their day). Event ids come from
  `GET /api/events`; backed by a new `GET /api/events/{id}` lookup. Per-camera
  links (`/events/{camera}`) now always land on that camera's most recent event,
  even when the last 24 hours were quiet.

- **"Last event" sensor in Home Assistant**: cameras that record events get an
  MQTT sensor whose state is the newest event's id, published (retained) the
  instant the event starts, at the same moment as the motion trigger. A
  notification automation can point its tap action at
  `…/events?event={{ states('sensor.<cam>_last_event') }}` for true one-tap
  alert-to-clip. Labels and start time ride along as attributes.

- **Deep-linked clips start muted on a fresh page load**: when the Events page
  auto-opens a clip on a full navigation (a notification tap), playback begins
  muted, no surprise audio, and no autoplay-blocked freeze. Clicking an event
  yourself keeps sound on as before.

### Changed

- **Beta tags retired**: two-way talk, timeline fast playback and scheduled
  capture have proven themselves, the BETA pills and wording are gone. (Talk
  remains opt-in via `ui.talk`, unchanged.)
- **Timeline toolbar tidied**: the controls are grouped into labelled clusters
  (date · transport · speed · view) inside subtle pills instead of one long run
  of buttons, and the clock/zoom/help settle at the right edge, easier to scan
  and it wraps by group on narrow screens.

### Fixed

- Suffixed builds (test images, prereleases like `0.8.5-events-test`) no longer
  see every published release as an "update": the version comparison now uses
  the numeric prefix instead of silently falling back to 0.0 when the suffix
  didn't parse.

## 0.8.4

### New

- **On-demand clip recording**: record a camera on command, regardless of
  what it detects. Two triggers, one shared session per camera:
  - *Web UI*: every camera tile's toolbar carries a ⏺ record button (next to
    the mic in the maximized view). While recording, a red chip with a
    countdown sits on the video wherever the tile is shown, including for
    recordings started from Home Assistant, and clicking it (or the button
    again) stops early. `POST /api/cameras/{name}/record` for scripts.
  - *Home Assistant*: a `Record on demand` switch per camera (cameras the
    server records events for); `ON`/`OFF` on `{base}/{camera}/record/set`
    works for non-HA consumers too. Typical use: "record while the door is
    open".
  Most Reolink firmwares can't be told to record, but Neolink is the recorder,
  so it doesn't need their cooperation. Each trigger records **one clip**,
  pre-roll included, and **stops by itself** at `max_clip_seconds` (the HA
  switch flips back OFF; retrigger for longer) or when stopped early.
  Retention applies and the footage shows in the timeline/review strip labeled
  **External**. The trigger bypasses the event-type filter and capture
  schedule (explicit intent beats detection rules) but respects the
  per-camera events switch.

- **Home Assistant add-on**: Neolink.NET now installs as a native add-on on
  Home Assistant OS/Supervised: add the repository (one-click badge in the
  README), install, list your cameras in the add-on's Configuration tab,
  start. The MQTT connection to the Mosquitto broker add-on is wired
  automatically at every start, recordings land on the media share so clips
  appear in HA's media browser, and the web UI opens straight from the add-on
  page. Prebuilt amd64/aarch64 add-on images ship from the same release
  workflow; the plain-Docker route is unchanged.

- **Per-camera recording status in Home Assistant**: every recording-capable
  camera now carries a `Recording` binary sensor that is ON while the server
  is actually writing its footage, an event clip (camera detection or
  on-demand) or a continuous segment. The on-demand switch is deliberately
  named *Record on demand* so it can't be mistaken for a recording master
  switch next to a camera that already records continuously (setups that saw
  the earlier `Record` name keep their entity id, same discovery unique id).

### Changed

- **All detection sensors appear in Home Assistant immediately**: package,
  line crossing, intrusion and loitering used to be announced only after
  their first detection, so a freshly connected camera showed just the core
  four (motion/person/vehicle/animal) and automations for the smart types
  couldn't be built until one had already fired. Every detection type now
  gets its binary sensor up front; types the camera never pushes simply stay
  Clear. (The doorbell press event still appears on the first ring, a dead
  doorbell trigger on non-doorbell cameras would be worse than a late one.)
- Phone tile chrome slims down: the camera name now floats translucently over
  the tile's top-right corner instead of occupying the bottom bar, and the
  recording indicators shrink to a blinking dot, no more `REC` label (the
  on-demand chip keeps its countdown).

## 0.8.3

### New

- **The server reports itself to Home Assistant**: alongside the cameras, MQTT
  discovery now creates a "Neolink.NET Server" device carrying the monitor
  page's vitals, CPU, memory, storage free/used, recordings size, recording
  write rate, viewers, cameras online/recording and the start time. Published
  every `mqtt.stats_interval` seconds (default 60, minimum 5, 0 turns the
  device off): the cadence is also editable in the web UI's server settings
  under *MQTT / Home Assistant*.

- **Timeline precision controls**: frame-level review without leaving the
  browser:
  - *Zoom*: scroll or pinch on the lanes to zoom from the full 24 h down to a
    one-minute window (double-click, the zoom chip or `0` resets; Shift+scroll
    pans). The ruler adapts from hours down to seconds as you go.
  - *Day overview*: a slim always-visible strip of the whole day above the
    lanes, drag its highlighted window to move the zoomed view.
  - *Hover readout*: a hairline with the exact time (tenths when zoomed tight)
    follows the mouse across the lanes.
  - *Transport cluster*: previous/next event hop, −10s/−1s/+1s/+10s around
    play/pause, with 0.1 s nudges for near-frame stepping (paused seeks now
    land within 0.05 s).
  - *Keyboard*: Space/K play-pause, ←/→ step (Shift 10 s, Ctrl 0.1 s), J/L,
    ,/. nudge, [/] event hop, +/−/0 zoom, T to type an exact time: the `?`
    button shows the cheat sheet.
  - *Slow motion*: ¼× and ½× join the playback speeds.
  - The clock is clickable: type 16:39:12 and you're there.

### Changed

- Server settings panel: the header now carries a live "● N unsaved" badge and
  the Save/Restart buttons live in a pinned footer with the unsaved-changes
  notice, no more scrolling to find out whether edits were written. Save
  errors and status also surface in the footer, always visible.
- **Mobile viewing polish**:
  - Pinch-to-zoom on any zoomable video surface (maximized tile, theater,
    quick view, fullscreen): the HUD pill is now a convenience, not the only
    way in.
  - The zoom pill no longer squats over the picture on phones: it is smaller,
    translucent, and fades away after a moment, tap the video to bring it
    back.
  - Phones no longer get force-fed the main stream: tapping a camera opens its
    SUB stream, and maximizing a tile skips the automatic sub→main upgrade on
    touch devices, decoding 1440p+ into a phone screen is what made previews
    stutter on iPhones. Main remains one tap away in every stream picker.
  - Smoother live playback on iOS: media appends are batched (Safari's
    per-append cost at per-frame granularity starved the decoder), the player
    honors ManagedMediaSource's streaming hints, catch-up is gentler on
    Safari's pipeline, and no seeking happens while the app is backgrounded.
  - While a camera is maximized on a touch device, the hidden tiles pause
    instead of decoding invisibly in the background, that hidden load is what
    made phones feel mushy. Their streams keep flowing, so restoring resumes
    them near-live instantly; desktop keeps everything running as before.

### Fixed

- **Camera sensors going "Unavailable" in Home Assistant, and the missing
  "Neolink.NET Server" device**: one bug: discovery configs were serialized
  with explicit nulls for unset fields ("icon": null on the motion/person/
  vehicle/animal sensors, "device_class": null on PTZ buttons,
  "unit_of_measurement": null on the server sensors). HA rejects such configs
  and silently drops the entity. Existing camera entities coasted on their
  previously-retained configs until the next HA restart replayed the poisoned
  ones, then they flipped to Unavailable; the brand-new server device never
  appeared at all. Every discovery publish now omits unset fields entirely,
  and the fixed build heals HA on its next connect by overwriting the
  retained configs with valid ones, no HA-side action needed.
- **iOS: maximize/minimize buttons respond on the first tap, immediately.**
  `touch-action: none` had been applied to the whole maximized tile for
  pinch-zoom, which degrades WebKit's tap→click synthesis for the buttons
  inside it (taps took seconds to register). It is now scoped to the video
  element only: pinch is unaffected, buttons get native tap semantics back.
- **iOS: minimizing a maximized camera no longer needs two taps.** WebKit
  turns any content-revealing :hover into "first tap hovers, second tap
  clicks", and the tile controls' always-visible override was gated on
  viewport width, a phone held in landscape missed it. It is now gated on
  pointer type (touch), which is what the rule actually meant.
- **iOS: the fullscreen button works.** iPhones have no element-fullscreen API
  at all; the button now falls back to WebKit's native video fullscreen
  (webkitEnterFullscreen) and bridges its exit event so the UI notices, same
  as any other browser.
- Live players now log a per-stream health line to the browser console
  (every 30 s, only when something happened): skips over footage that never
  arrived (server/network drops) vs live-edge resyncs vs stalls, the
  distinction that tells you WHERE playback problems come from.
- **Live view on iPhone/Safari**: Safari on iPhone has no classic MediaSource,
  since iOS 17.1 Apple ships ManagedMediaSource instead, so every stream
  failed with a misleading "codec not supported" message (even plain H.264).
  The player now detects and uses ManagedMediaSource where that's what the
  browser offers, following Apple's contract (remote playback disabled,
  streaming hints drive the buffer pump). Browsers with neither API get an
  honest message; a genuine codec gap (H.265 without hardware decode) still
  suggests the sub stream.
- The timeline's buffering spinner no longer lingers after pausing: the veil
  now follows the video element's own events, so it clears the moment the
  paused frame is ready (and appears instantly on a genuine mid-stream stall).
- Content-free smart-event pushes (an empty `yoloWorldEventList`, sent
  constantly by some firmware) no longer land in the Info log on every
  reconnect: the capture aid only surfaces msg-600 payloads that actually
  carry data. `NEOLINK_DEBUG_ALARMS=1` still logs everything.

## 0.8.2

### Changed

- Timeline: playback starts automatically when the page opens and after
  switching days, previously the day sat paused until Play was pressed,
  which made the tiles look frozen. Pause is one click away as before.

### Fixed

- **Seeking recorded footage no longer takes forever**: two halves, no
  migration required:
  - New recordings: when a segment or event clip closes, it is finalized in
    place into a classic indexed MP4 (one moov with full sample tables)
    instead of remaining a per-frame-fragmented stream. Browsers previously
    had to crawl thousands of tiny fragment headers with range requests to
    build a seek index: barely noticeable on localhost, minutes over a
    remote link. No media bytes are rewritten, and a crash mid-recording
    still leaves a playable fragmented file.
  - Existing footage (and the segment currently being recorded): served
    through an on-the-fly index, the server synthesizes the same classic
    moov in memory (one sequential header scan, ~20 ms for a 256 MB segment,
    cached) and presents the file byte-mapped as a classic MP4. Terabyte
    archives are never modified (files stay bit-identical) and read-only
    storage works. Jumping into a 256 MB segment now lands in ~100 ms in the
    timeline either way, at a handful of range requests.
- The review strip no longer occupies the top of the live view when the strip
  filters hide every pending event: it collapses like it does with nothing to
  review, except while the filter editor is open (so filters can be adjusted
  back).

## 0.8.0

### New

- **Per-camera capture schedule (beta, opt-in)**: switch *Scheduled capture*
  on in camera settings → *Recording* to choose the days of the week and the
  time of day that camera records events, day chips plus a from/until window
  that can span midnight (e.g. 22:00–06:00 for nights-only). Applies to all
  selected event types; anything arriving outside the schedule is discarded.
  Off by default (capture at all times), and switching it off keeps the
  schedule for later instead of deleting it.
- **Home Assistant: every detection type is now a sensor**: package,
  line-crossing, intrusion and loitering join the motion/person/vehicle/animal
  binary sensors. They are announced on their first detection, so cameras
  without those features don't grow dead entities.
- **Home Assistant: "Visitor" doorbell sensor**: the doorbell press now also
  pulses a binary sensor that HA clears by itself a few seconds later, the
  existing *event* entity keeps the press history but always displays the last
  press, which read as a button stuck "pressed" on dashboards. Repeated
  "visitor" pushes while the chime rings no longer count as extra presses.

### Fixed

- Timeline playback shows a buffering spinner while a video is still loading
  under the cursor, instead of looking frozen with no indication.
- The timeline's play button no longer looks like the previous/next-day
  arrows: day navigation uses thin chevrons, play/pause is a solid accent
  pill with a filled glyph.
- On phones, a video tile's controls no longer overflow off the right edge of
  the screen: the camera name shrinks to an ellipsis and the buttons compact,
  so every icon stays reachable.

### Changed

- The server version moved from the sidebar's footer to the right edge of the
  top toolbar, so it stays visible with the sidebar collapsed.

## 0.7.0

### New

- **Two-way talk (beta, opt-in)**: a mic button on talk-capable cameras
  (doorbells etc.) streams your microphone to the camera's speaker, browser
  PCM is resampled and ADPCM-encoded server-side, no plugins. Disabled by
  default; enable in *Server settings → Web UI → Two-way talk*. Requires HTTPS
  (or localhost) for microphone access. While talking, an animated indicator
  overlays the video and the camera auto-unmutes.
- **Battery cameras (Argus etc.)**: auto-detected, with a charge badge in the
  sidebar (bolt while charging) and sleep-friendly behavior, the camera dozes
  while nobody watches and reconnects when a stream is opened, showing a calm
  "asleep" badge instead of offline-red. Per-camera `"always_on": true` holds
  it awake for events/recording. Direct TCP only (UID/P2P relay cameras are
  not supported); a sleeping camera cannot be woken remotely.
- **Perimeter protection events**: line-crossing / intrusion / loitering
  alerts configured in the Reolink app become their own event types with their
  own icons, so recordings can trigger on a crossed line instead of any person
  in view, no non-detection zones needed. **Off by default**: tick the new
  chips in the camera's *Event types* filter to record them; untouched setups
  keep recording exactly what they did before. Verified against real hardware
  (`smartAiTypeList` pushes); older token dialects handled too.
- **Timeline playback speed (beta)**: 1×/2×/4×/8×/16× chips on /timeline,
  persisted per browser. Playback is adaptive: if the server or the browser
  can't sustain the chosen speed, the timeline slows to match the slowest
  healthy stream ("catching up…" pill) instead of seek-storming; broken files
  are skipped rather than freezing the day.
- **Versioning**: the app reports its version (startup log, `--version`,
  `/api/features`, bottom of the web UI sidebar); release images self-report
  their git tag.
- `NEOLINK_DEBUG_ALARMS=1` capture mode: logs every alarm/smart-event push
  with full raw XML at Info level, for mapping new firmware dialects without
  the packet flood of full debug logging.

### Fixed

- **Event clips no longer run to the maximum length on chatty cameras**:
  repeated all-clear pushes kept re-arming the post-roll, so events often
  lasted exactly `max_clip_seconds`. The post-roll now arms once when motion
  stops: clips end ~`post_seconds` after the last detection.
- Opening a camera's settings panel no longer fails while feature discovery is
  slow: capability probes run in parallel and aborted requests are handled
  cleanly.
- The web UI's restart button no longer trips an `ObjectDisposedException` in
  the shutdown path (visible when debugging).
- Timeline fast playback keeps its speed across recording-segment boundaries.

### Changed

- Server settings panel warns about unsaved changes and highlights the save
  button until they are written.
- Camera-side protocol logs are tagged with the camera name instead of the
  ambiguous `ch0`.
- Performance: hot-path logging no longer builds strings at disabled levels;
  codec parameters are only scanned on keyframes; the timeline syncs all
  players in one interop call per tick.
- GitHub Actions pinned to commit SHAs and kept current via Dependabot.
