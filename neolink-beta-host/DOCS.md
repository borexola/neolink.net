# Neolink.NET (beta, host network)

The beta build of Neolink.NET on the host's network, for UDP-only battery
cameras. It is the **Neolink.NET (host network)** add-on with the code from the
`beta` branch: new features and fixes before they are released, less tested.
What host networking changes is described in that add-on's documentation:
https://github.com/borexola/neolink.net/blob/main/neolink-host/DOCS.md

## Trying it

It binds 8654 and 8655 on the Home Assistant host, so stop any other
Neolink.NET add-on first.

1. Stop the add-on you run now. Leave its **Start on boot** as it is.
2. **Before the first start**, copy its settings: with the file editor or Samba
   add-on, copy everything under `addon_configs/…_neolink_host/` (or
   `…_neolink/`) into `addon_configs/…_neolink_beta_host/` (same prefix; create
   the folder if it is not there yet). It is a copy: the add-on you came from
   keeps its own settings.
3. Start this add-on. Recordings and events in `/media/neolink` are shared, so
   they show up as before.
4. If the log says a port is **already in use**, another Neolink.NET add-on is
   still running: stop it and start this one again.

Started without the copy, it is a new install: only the cameras from its
Configuration tab, recording to its own folder, `/media/neolink-beta`, so your
existing recordings are left alone. To bring your settings in afterwards, stop
it, do step 2 (overwrite what it created) and start it again; you can then
delete `/media/neolink-beta`.

## Good to know

- The version always reads `beta`, so Home Assistant never offers an update:
  uninstall and install again to pull a newer build. Leave the delete-data box
  unticked and your cameras and web UI settings stay; the Configuration tab
  resets, so set it again.
- It does not start on boot: after a Home Assistant restart your usual add-on
  comes back, not this one.
- To go back, stop this add-on and start the one you used before. Do not copy
  the beta's settings back to a released version.

Project docs, issues and source: https://github.com/borexola/neolink.net
