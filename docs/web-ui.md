# Web UI

The built-in browser UI, no plugins, no transcoding, no GStreamer. Serve it
on `web_port` (default 8655) or turn it off with `"webui": false`.

## Live viewing

- Video arrives as **fMP4 over WebSocket + Media Source Extensions**: a
  ~0.35 s cushion for cameras that deliver per-frame (it grows only if the
  link stutters), more for cameras that batch whole GOPs (an adaptive jitter
  buffer measures each stream's cadence).
- **Only what you watch is streamed**: with one camera open, the other tiles
  hold no stream. On a computer, a tile shows its last picture (at most two
  minutes old) with "connecting…" until its video plays, grey and dark after
  10 s; signing out removes these pictures. Touch devices skip them.
- **When the browser finds no free video decoder** the tile tries again at once,
  then uses the camera's sub stream if available. The tile keeps probing HD even
  if the sub stream is down, and returns to the sub stream if an HD probe
  disconnects or shows no frame within 10 seconds. Sleep-friendly cameras retry
  decoder failures on the selected stream at the normal three-second interval.
  On Linux, Chromium-based browsers can run out of hardware decoders when
  several videos are open and may have no software fallback for H.265.
- **Audio** for AAC cameras: streams start muted (browser autoplay rules), the
  speaker button unmutes; event clips and 24/7 recordings carry audio too.
  ADPCM-only cameras play audio via RTSP only.
- **H.265 main streams** depend on the browser's HEVC support. If the browser
  reports that the codec is unsupported, the UI falls back to the H.264 sub
  stream if available. The RTSP side serves H.265 regardless.
- **Two-way talk (opt-in)** for cameras with a speaker: a mic button on the
  maximized tile / quick view streams your microphone to the camera
  (resampled and ADPCM-encoded server-side). Enable in *Server settings →
  Web UI*; needs HTTPS or localhost: browsers only expose the mic in secure
  contexts. Talk uses the system-default microphone unless you pick one
  under *Server settings → Connection* (per device, do this when the
  default is a headset amp or virtual cable, which capture only silence; the
  UI warns when a live talk session is carrying no signal). This matters
  especially in the desktop app, whose permission prompt has no device
  picker of its own.

## Layouts

Five wall modes, **Grid** (1–16 tiles), **Focus** (hero + thumbnail strip),
**Mosaic** (classic CCTV wall), **Theater** (one camera), **Free** (draggable
floating windows), with per-tile stream selection (main/sub), maximize and
browser fullscreen. Signed-in accounts keep their layouts, tiles and filters
server-side, so they follow you across browsers; signed-out browsers fall
back to localStorage.

## Adding cameras

Settings → Cameras edits `config.json` in place. **Auto discover…** opens a
dialog that scans a subnet (`10.1.1.0/24`), an address range
(`10.1.1.10-60`) or several, comma-separated, up to a /21 each; it starts with
the server's own subnet and always adds the subnet of every configured camera.
Each plug-in Reolink camera found is listed by its Baichuan port and, where
ONVIF is on, with its model and name (asked of each address directly, so a
camera VLAN the server is not on answers too); **Add…** closes the dialog and
opens the add-camera form with the address and name filled in. Battery
cameras do not answer a scan: add those by UID. A camera whose IP has changed
is followed automatically and shows *now at …* with a **Use new address**
button that updates the file.

## Camera settings & controls

The ⚙ panel next to each camera is built from what the camera itself
reports: device info, full stream encode tables, battery status, and, where
supported, PTZ, optical zoom/focus, status LED / floodlight with
brightness, PIR, a latched siren, privacy mode and reboot. Over the camera's
HTTP API (beta) it adds picture sliders, day/night and anti-flicker, HDR,
speaker volume, motion and per-type AI detection sensitivity, the on-screen
display, PTZ presets, doorbell quick replies and a firmware-update badge.
Over Baichuan (beta, no HTTP API needed) it adds the SD-recording switch,
automatic reboot, PTZ guard position and patrols, privacy masks, doorbell
chimes (volume, light, silent mode) and smart-detection rule sensitivity;
these apply at once. A camera without an HTTP API also gets its picture
sliders, speaker volume, PTZ presets and AI sensitivity over Baichuan.
Device settings **stage** and are sent only on "Apply to camera", with an
up-front warning when a change restarts the stream or reboots the camera.
The **PORTS tab** shows the camera's own service switches (HTTP, HTTPS,
RTSP, ONVIF…) read live, and can enable HTTP/ONVIF right from Neolink
(admin only, behind a confirmation).

**Non-Reolink (generic RTSP) cameras** get the same panel, built over
**ONVIF** instead: model/firmware/serial on the identity strip, the media
profiles' resolution/framerate/bitrate (over Media or the newer Media2), the
imaging sliders with day/night, pan/tilt with saved presets (only when the
head really pans and tilts), an optical-zoom slider, where the name and
timestamp overlays sit, and reboot. Their **detections** come over ONVIF's event service, so event
recording, notifications, the events page and Home Assistant's motion sensors
all work for them too.
Each section appears only if that camera's ONVIF services answer for
it; what ONVIF cannot do is left out rather than offered and refused (it can
move an overlay but not switch it off, and there is no ONVIF hue,
anti-flicker, flip/mirror, HDR or single focus slider). There is no PORTS tab: that table is
Baichuan's. A camera with ONVIF switched off still streams and records; its
panel just shows less. See [Non-Reolink cameras](generic-cameras.md) for where ONVIF is looked for and how
to point it somewhere else.

### Detection zone

Every camera has one, behind **Edit zone…**: drag boxes over the camera's
own picture to mark what is worth watching, in Block or Watch mode, then
apply. Where it is KEPT depends on the camera and the editor says which,
**on the camera** for a Reolink with its HTTP API (the same grid the Reolink
app edits, governing the camera's own motion and AI alarms) and for a
non-Reolink camera whose ONVIF analytics runs a cell motion detector (its own
motion grid, which governs its motion alarms only), or **on Neolink** for any
camera that keeps no zone of its own (generic RTSP without such a detector,
and Reolink models whose firmware carries no grid). A Neolink-kept zone writes
nothing to the camera and leaves its own alerts alone; it governs what
Neolink watches: today, the live object boxes. Cameras with no snapshot
command of their own get the editor's backdrop from the stream Neolink is
already carrying, decoded with ffmpeg.

A camera that keeps a zone per detection type shows one chip per type. To
use one zone for all of them, press **Copy … zone to all**: the zone as drawn
is written to every type at once, with no need to apply first, and the chips
show which took it. A type with a different grid gets the zone fitted to it.
Switching to another type over changes that are not applied asks first.

## Events, timeline, export

- New events land in a **review strip** at the top; the Events page keeps the
  full history grouped by day and is **deep-linkable**
  (`/events/{camera}`, `/events?event={id}`).
- The **Timeline** scrubs all cameras in sync, with coverage bars, event
  marks and a footage calendar. The **Studio button** flips it into a
  video-editor arrangement (monitors on top, tracks docked below); the
  divider between monitors and tracks drags to taste, and every tile's
  camera button (or `S`) saves the frame under the cursor as a PNG.
  With 24/7 recording on and Events only off, Next event (`]`) goes on to
  the newest footage after today's last event.
- **Events only** (beta), on the timeline's toolbar, plays the day as just
  its incidents: from wherever the cursor stands, playback hops to the next
  event, plays through it, hops again, and pauses after the day's last
  event (Play at that point starts the reel over). It obeys the EVENTS
  filter: hide a category and it is skipped too. Off by default; the
  classic continuous play-through is untouched.
- **Recording is switched on from Settings → Recording.** The example config
  ships with the `recording` section commented out, so a fresh server keeps
  no footage; the tab asks for a storage path and enables it, and offers a
  confirmed **Disable recording** to remove the section again. Footage
  already on disk is never touched either way, and a restart applies the
  change. Under Docker the storage path must be a mounted volume.
- **Export** downloads a chosen period of one camera's day: one combined
  MP4 (joined without re-encoding, trimmed to the range) or a zip of the
  original segments. The dialog pre-fills the zoomed window and shows the
  size first; mind that a full high-bitrate day is tens of gigabytes.

## Camera SD-card playback (beta)

The Events page's **SD card** mode lists and plays the recordings a camera
stored on its own card: footage from when the server was down, and
battery-camera clips that never streamed. Day calendar from the camera,
playback with scrubbing, download. Uses the camera's HTTP API, or Baichuan
when it has none or won't serve a clip; what the camera records onto its card
is configured in the Reolink app. A Video Doorbell serves clips over HTTP only
with RTMP enabled (Ports tab); otherwise they come over Baichuan, which needs
ffmpeg. Encrypted recordings ask for the recording password.

On the timeline, the **SD card** switch (beta, off by default, remembered per
account like **Events only**) plays a battery camera's own copy of each event
for the seconds before Neolink's recording began, and draws a thin strip along each lane's
foot for everything the card holds that day (a sleeping camera is not woken for it).
See [battery cameras](battery-cameras.md).

## Install as an app (PWA)

Chrome/Edge show an install icon in the address bar; iPhone/iPad use
Safari's *Share → Add to Home Screen*; macOS Safari has *File → Add to
Dock*. The installed app is the same live UI in its own window, nothing is
cached, so it is always as current as the server. Requires a secure context
(HTTPS or localhost); on plain `http://lan-ip` the install option is hidden
though the UI works as always.

## Mobile app

Once the Android app has a public release, the sidebar of a desktop browser
suggests it (with a link to its releases page) until you dismiss it, your
account uses the app or a phone is in your list; the update banner goes first. Phones that use the app
show as *Mobile app: 2 phones* above the account row: hover or tap for name,
version and last seen. Each account sees its own phones, the admin sees all.
Without accounts it lists the app versions seen, as phones cannot be told apart.
Phones with an older app than the newest release are counted there, with a
link to it. `/api/auth/status` tells the app which app levels this server
fits (`app.level`, `app.oldest`).

## Browser alerts (per user)

The settings *Alerts* tab picks which detections pop a system notification,
camera by camera, plus per-camera offline alerts and system alerts (storage
full, overload, write failures). Clicking a detection alert opens the exact
clip. Fires while the app is open (tab or PWA, foreground or minimized),
with per-camera cooldowns; preferences follow your account. Needs HTTPS or
localhost, like two-way talk.

## Accounts & sign-in protection

Accounts live on the *Users* tab (admin): the admin manages users and
passwords, and normal users view, control and review without touching server
settings. Controls that stop recording (suspend, reboot, privacy mode, the
camera's own SD recording) are the admin's.

A **viewer (read-only)** account, chosen per user on the same tab, can only
watch: live video, recordings, the Timeline, events, search, SD card
recordings and downloads, plus its own layout and language. It has no camera
controls, talk, settings, bookmark saving, reviewing or deleting, and the
server refuses them too. It combines with a per-camera limit. The server
applies a change at once; open pages show it within about ten seconds, the
Timeline within a minute.

A Timeline **bookmark** belongs to the cameras shown when it was saved, or to
the focused one. An account limited to some cameras sees only bookmarks whose
cameras it may all see; not the ones saved before 2.0.0, with no camera shown,
or with a camera deleted since.

RTSP logins are separate: the role and the camera limit do not cover the RTSP
port, and without RTSP users anyone on the network can open the streams there.
Releases before 2.0.0 treat viewers as normal users. If an older release
rewrites `users.json`, restore the Viewer role after upgrading again.

On 1.2.9 or older, adding or deleting a bookmark drops the camera lists from
all saved bookmarks. After upgrading again, limited accounts cannot see
those bookmarks and must save them again. Instant timeline scrubbing is
unavailable on 1.2.9 and older, but saving camera recording settings there
does not change the global switch when you return to 2.0.0.

The same tab holds **sign-in protection**: an account locks for a
set time after a set number of failed sign-ins (10 unless changed), and an
address that keeps failing across accounts (password spraying) is blocked
outright. The first-run setup switches it on; an install from before it
existed stays off until you switch it on, since refusing a valid password is
not something an upgrade should start doing by itself. The first-run setup
itself only accepts LAN callers (`ui.remote_setup` lifts that), so a server
exposed before its admin exists cannot be claimed from outside; the
admin-password reset (`ui.reset_admin_password`) is LAN-only the same way and
the flag turns itself off after one reset. Locked-out
callers get one generic answer
whether the account exists or not, every lock is logged with its source
address (fail2ban-friendly), and the panel lists live lockouts with an
"unlock everything now" button. A server restart also clears every lock:
the way back in if you lock yourself out.

Behind a reverse proxy (Home Assistant ingress, nginx, Caddy) the caller's
real address comes from the forwarded-for header the proxy adds: the last
hop, the only one the proxy itself vouched for, so a caller cannot forge a
fresh address by sending the header themselves. A proxy that adds no such
header leaves every sign-in looking like the proxy, in which case account
lockouts carry the load and the per-address block is best left off.

## Sign in through an identity provider (OIDC)

People can sign in through your own OpenID Connect provider (Microsoft Entra
ID, Authelia, Authentik, Keycloak, Pocket ID and others) instead of typing a
Neolink password. It is off by default, set up on the *Users* tab under
**Identity provider**, and applies as soon as you save: no restart.

1. At the provider, register a confidential ("web") client with the redirect
   URL `https://<your address>/oidc/callback` and note its client ID and secret.
2. In **Identity provider**, switch it on and fill in the provider address,
   client ID, client secret and the same redirect URL.
3. On each account that should use it, set **provider login…** to that
   person's username at the provider (for Entra ID, their sign-in email).

| Provider | Provider address |
|---|---|
| Microsoft Entra ID | `https://login.microsoftonline.com/<tenant-id>/v2.0` (your own tenant, not `common`) |
| Authelia, Pocket ID | the provider's own address, e.g. `https://auth.example.com` |
| Authentik | `https://<authentik>/application/o/<application-slug>/` |
| Keycloak | `https://<keycloak>/realms/<realm>` |

Only accounts you gave a provider login can sign in this way; nobody is
created automatically, and the admin stays the one admin. The first sign-in
pins the account to that person's permanent ID at the provider, so a later
rename or a reused username cannot take the account over. Saving the provider
login again unlinks it and signs the account out everywhere.

The **Sign in with…** button only appears when the page is open at the address
in the redirect URL, which must be `https` (plain `http` works for `localhost`
only). So it is not offered through Home Assistant ingress or in the desktop
app; password sign-in keeps working everywhere. **Skip the sign-in screen**
sends a signed-out browser straight to the provider, once per browser session,
so signing out or a refused sign-in still leaves you at the password form.

Sessions last 30 days like any other and do not follow the provider: to cut
someone off, unlink or delete their account. If a provider refuses the sign-in
the server log says why. Two settings cover unusual providers: **Username
claim** (default `preferred_username`) and sending the client secret in the
request body instead of the Authorization header.

### Signing in from the mobile app

The app signs in through the same provider in the phone's browser (RFC 8252),
with no change at the provider. It opens
`<redirect home>oidc/start?app=<S256 challenge>&return=net.neolink.app:/sso`;
after the provider, the server sends a one-time code (no token) back to
`net.neolink.app:/sso`, and the app trades it with
`POST /api/auth/sso/redeem {"code","verifier"}` for a normal 30-day session.

- The code works once, for 60 seconds, and only with the verifier behind the
  challenge the app sent. Every failure gets the same `401`, and failures count
  toward sign-in protection like wrong passwords (the address, and the account
  whose code it was).
- The provider is asked to show its login page every time (`prompt=login`), so
  no page or other app can get a code silently from a live provider session.
- No other return address is accepted, so the route cannot redirect anywhere else.
- `/api/auth/status` lists the app address as `sso.app` when this is offered.

## Language

The UI ships in English, French, German, Spanish, Dutch, Polish and
Portuguese. Every language beyond English is AI-translated and cannot be fully
verified for accuracy: corrections are very welcome (the catalogues are plain
JSON). The first-run "Secure this server" dialog
asks for the language alongside the admin account, that choice becomes both
the admin's own and the server default. Afterwards it lives under
⚙ → *Language*, a tab every account gets: your pick applies to the whole UI
**instantly** (no restart, no reload) and is saved to your account, so it
follows you to other browsers. The admin separately sets the *server default*:
what the sign-in screen uses and what accounts that never chose follow. A
cookie carries the choice into the first frame of the next page load, so
there is no English flash. For provisioned deploys, `ui.language` in
`config.json` seeds the default on a server whose state has none yet.

A string a catalogue does not cover falls back to its English original, so a
partial translation is still a working UI. Adding a language is one embedded
JSON file (`src/Neolink.WebClient/Localization/{code}.json`, keyed by the
English source text) plus one entry in `Localization/Lang.cs`.
