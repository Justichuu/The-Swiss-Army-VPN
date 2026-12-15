# Justichuu's Swiss Army VPN

## Read order

```
README.md > CONTEXT.md > ROADMAP.png > SECURITY.md
```

Read left to right. Do not start in the middle.

**This chain is the interface.** An agent parses in order, so the order carries
meaning the same way the words do. Two rules keep it usable:

1. **Update on every read.** If you read this file and any part of it is now
   wrong — a path, a version, a link in the chain above — correct it before
   doing anything else. A stale chain silently misroutes every agent that comes
   after you, and the cost compounds.
2. **One in, one out.** The chain is an engine: exactly one entry point, one
   exit, and whatever parts it needs between them. Reorder, add or remove the
   internals freely — that is the variable part. Never add a second entry
   point. Work that must run alongside this is a *separate* engine fed from
   this one's output; engines may be multitasked in parallel, but a single
   engine with two mouths has no defined order, and order is the whole point.

---

A small Windows window for a VPN that Windows already knows how to run. It can lock the rest of the internet if that VPN drops.

![Swiss Army VPN remaining states](docs/media/vpn-working-demo/vpn-working-demo.gif)

Bring your own login. This is not a VPN shop. This is not NordVPN the company.

If you have never installed a tool from GitHub, start at [the pamphlet](docs/book/en/PAMPHLET.md) or [Start here](docs/book/en/START.md). Other languages live in [the short book](docs/book/README.md).

Green shut eye: hidden. Red open eye: watched. The lid moves; a hidden eye does not blink open.

## What it does

- Connects one Windows IKEv2 profile named Swiss Army VPN
- Can arm a whole-computer kill switch
- Can show tunnel traffic and a protected ping when you ask
- Lets you pick a Swiss server, another official NordVPN host, or any safe IKEv2 host you bring
- Checks release files by checksum
- Installs, uninstalls, and has Emergency Unlock

## What you need

- Windows 10 or Windows 11, with Windows Firewall turned on
- A VPN login that works with Windows IKEv2

## Install

1. Open the [latest GitHub Release](https://github.com/Justichuu/The-Swiss-Army-VPN/releases/latest).
2. Download `Swiss.Army.VPN.Distribution.<VERSION>.zip` (a zip you build yourself has spaces instead of dots). Do not use the green **Code → Download ZIP** button. That zip is source, not the app.
3. Keep the matching source zip beside it if you share the app.
4. Extract the folder. Do not split the files.
5. Run `Install Swiss Army VPN.exe`.
6. Open the window. Choose **SET UP SIGN-IN**. Type the username and password for this VPN.
7. Choose **CONNECT + ARM** to connect with the kill switch on. Choose **DISCONNECT + UNLOCK** when you are done.

Installing or changing the lock needs administrator permission. Logins are never in the zip.

## Choose a server

The **SERVER** box lists the packaged Swiss pool. Pick one or type a host, then **APPLY**. The mode next to **CURRENT** is the check:

- **Swiss NordVPN** wants `ch<number>.nordvpn.com`
- **Any NordVPN** allows `us1234.nordvpn.com`
- **Bring your own** allows a safe IKEv2 hostname or IPv4 address

Bring-your-own still uses Windows IKEv2 and the login from **SET UP SIGN-IN**. WireGuard and OpenVPN are not driven by this window. Fresh installs start on the packaged Swiss server.

Disconnect and unlock before changing servers. The Start menu item **Choose Swiss VPN Server** can pick a quiet Swiss host by itself.

Private updates need GitHub CLI 2.96+ and `gh auth login` with a person who can read this repository. The app does not store that token.

## Build

Building needs Windows, Python 3 and the 64-bit C# compiler from .NET Framework 4. The tests are listed in [Witness](docs/book/en/WITNESS.md).

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\Build-Release.ps1
```

Output goes to `artifacts\builds\<version>\`.

## Important

The kill switch can cut the whole computer off the internet. That is the point. **DISCONNECT + UNLOCK** gives the net back. If the window is gone, use Emergency Unlock.

The kill switch will not arm while an adapter it cannot cover is active, such as a Teredo, ISATAP or 6to4 tunnel.

**Live monitor** is off until you tick it. When on, it can ping `1.1.1.1` and ask `api.ipify.org` and `api6.ipify.org` for your public address. It does not test DNS or browser WebRTC.

Builds are unsigned. SmartScreen may complain. The verifier checks checksums. It does not sign the file.

![Swiss Army VPN roadmap](ROADMAP.png)

## Love

```text
⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀
⢻⣿⡗⢶⣤⣀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⣀⣠⣄
⠀⢻⣇⠀⠈⠙⠳⣦⣀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⣀⣤⠶⠛⠋⣹⣿⡿
⠀⠀⠹⣆⠀⠀⠀⠀⠙⢷⣄⣀⣀⣀⣤⣤⣤⣄⣀⣴⠞⠋⠉⠀⠀⠀⢀⣿⡟⠁
⠀⠀⠀⠙⢷⡀⠀⠀⠀⠀⠉⠉⠉⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⣠⡾⠋⠀⠀
⠀⠀⠀⠀⠈⠻⡶⠂⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⢠⣠⡾⠋⠀⠀⠀⠀
⠀⠀⠀⠀⠀⣼⠃⠀⢠⠒⣆⠀⠀⠀⠀⠀⠀⢠⢲⣄⠀⠀⠀⢻⣆⠀⠀⠀⠀⠀
⠀⠀⠀⠀⢰⡏⠀⠀⠈⠛⠋⠀⢀⣀⡀⠀⠀⠘⠛⠃⠀⠀⠀⠈⣿⡀⠀⠀⠀⠀
⠀⠀⠀⠀⣾⡟⠛⢳⠀⠀⠀⠀⠀⣉⣀⠀⠀⠀⠀⣰⢛⠙⣶⠀⢹⣇⠀⠀⠀⠀
⠀⠀⠀⠀⢿⡗⠛⠋⠀⠀⠀⠀⣾⠋⠀⢱⠀⠀⠀⠘⠲⠗⠋⠀⠈⣿⠀⠀⠀⠀
⠀⠀⠀⠀⠘⢷⡀⠀⠀⠀⠀⠀⠈⠓⠒⠋⠀⠀⠀⠀⠀⠀⠀⠀⠀⢻⡇⠀⠀⠀
⠀⠀⠀⠀⠀⠈⡇⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⢸⣧⠀⠀⠀
⠀⠀⠀⠀⠀⠈⠉⠉⠉⠉⠉⠉⠉⠉⠉⠉⠉⠉⠉⠉⠉⠉⠉⠉⠉⠉⠁⠀⠀⠀
```

The Nord app is heavy. This is unofficial. Not affiliated. [GPL-3.0-only](LICENSE).

Justichuu on GitHub: https://github.com/Justichuu
