# Security Policy

## Supported versions

Security fixes go into the newest release only. Older releases are not patched, so
please update to the [latest release](https://github.com/borexola/neolink.net/releases/latest)
before reporting.

| Version | Supported |
| --- | --- |
| Latest release | Yes |
| `beta` channel | Fixed in the next beta build |
| Older releases | No |

## Reporting a vulnerability

Please do not open a public issue for a security problem. Report it privately through
GitHub instead:
[Report a vulnerability](https://github.com/borexola/neolink.net/security/advisories/new).

It helps to include:

- the version (bottom of the web UI sidebar, or `neolink.net --version`)
- how it is installed: Docker, the Home Assistant add-on, or the Windows installer
- whether sign-in accounts are set up, and whether the server is reachable from outside your LAN
- the steps to reproduce it and what an attacker gains

## What to expect

Neolink.NET is maintained by one person in spare time. You should get a reply within
15-30 days. A confirmed problem is fixed in a new release, and the release notes credit you
unless you ask otherwise. Please give the fix time to ship before publishing details.

## Not vulnerabilities

These are documented design choices, not reportable issues:

- With no accounts created, the web UI and API are open to anyone who can reach the server.
- RTSP is unencrypted, and RTSP usernames and passwords travel in plaintext.
- Cameras use self-signed certificates, so the server does not validate them.
