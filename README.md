# kinekt

The Kinect v2 bridge of the Lift Trainer: a small C# program that reads the Kinect through the Kinect for Windows
SDK 2.0 and serves its bodies and colour picture, with a live page of the skeleton and its joint angles.

It is part of [konstruct](https://github.com/kamyar94/konstruct) and lives at `Quest3/03_Tools/KinectLive` there.

## What it does

`KinectBridge.exe`:

- reads the Kinect's body frames (25 joints a person, with their tracking state) and its colour camera;
- streams every body frame and its own status to pages over a WebSocket;
- follows one performer: the person it already follows while the Kinect tracks them, otherwise the one nearest a spot
  2.7 m straight in front of the Kinect; it sends that person's joints to the camera service (kamera) over UDP;
- serves the colour picture as a JPEG (unmirrored) or as the raw YUY2 frame, and the colour camera's lens, fitted from
  the SDK's coordinate mapper;
- reads colour frames only while pictures are asked for;
- turns the Kinect off when the last page closes and no colour picture has been asked for in the last 3 seconds; a
  colour request then turns it back on;
- has a demo mode that plays a synthetic lifting motion, marked DEMO DATA on the page;
- serves `kinect_live.html` and the files beside it.

`kinect_live.html`, the live page:

- **Skeleton**: front and side views, and trunk, neck, upper-arm, elbow, hip and knee angles coloured by their REBA
  band. **Stabilize** holds a hidden joint's last good position for up to 1 s, keeps bone lengths fixed and rejects
  impossible knee and elbow bends; **Mirror** flips the front view; **Smooth** smooths the joints.
- **3D avatar**: the worker avatar (`assets/worker.glb`) posed from the body, the calibrated cameras drawn where they
  stand, and each camera's picture with the avatar over it.
- **4 views**: the Kinect's, the cameras' and the combined bodies from the skeleton service, each with its own avatar.
- **Cameras**: replaces the arm and leg joints with those the camera service combines from the cameras and the Kinect;
  the panel below lists every camera and phone sensor.
- **Subject**: template subjects from `template_poses.js` in place of the live bodies, to check the avatar.

While the 3D avatar or the 4 views are open and the page is in front, the page holds the camera service's lease, so
the phones' cameras stay on.

## Requirements

- Windows 10 or 11, 64-bit.
- A Kinect v2 with the Kinect Adapter for Windows on its own power. Its USB cable goes straight into a USB 3.0 port:
  the Kinect v2 does not run through a USB hub or a USB 2 extension; an active USB 3.0 extension can work.
- The Kinect for Windows SDK 2.0, which provides `Microsoft.Kinect.dll`, and the Kinect for Windows Runtime 2.2
  (KinectService 2.2.1905). When the sensor delivers no frames, the page asks to check the runtime, the adapter's
  power light and the USB 3.0 connection.
- The .NET Framework 4, whose C# compiler builds the bridge. Visual Studio is not needed.
- A browser. The page loads three.js 0.160 from cdn.jsdelivr.net, so the 3D views need an internet connection.
- No Python.

## Build

The built `bin\` folder is not in the repository, and neither is `Microsoft.Kinect.dll`, which comes from the SDK.

1. Install the Kinect for Windows SDK 2.0. Its installer sets `KINECTSDK20_DIR`.
2. Run `build.cmd`.

`build.cmd` compiles `KinectBridge.cs` with `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe` for x64, against
`%KINECTSDK20_DIR%Assemblies\Microsoft.Kinect.dll` (or
`C:\Program Files\Microsoft SDKs\Kinect\v2.0_1409\Assemblies\Microsoft.Kinect.dll` when that variable is not set) and
`System.Drawing.dll`. It writes `bin\KinectBridge.exe` and copies `Microsoft.Kinect.dll` beside it. Without the SDK it
stops with "Kinect for Windows SDK 2.0 not found".

## Run

Double-click `Start Kinect Live.cmd`. It runs `build.cmd` when `bin\KinectBridge.exe` is missing, starts the bridge in
its own window with any arguments given to the script, and opens `http://127.0.0.1:18492/` in the default browser.
Press **Turn on Kinect**, or **Demo** for the synthetic motion; **Turn off** releases the sensor.

    bin\KinectBridge.exe [--port <n>] [--lan] [--root <folder>] [--kinect | --demo]

| Option | Default | Meaning |
|---|---|---|
| `--port <n>` | 18492 | TCP port of the page, the colour picture and the WebSocket |
| `--lan` | off | listen on every address and accept pages from other computers; otherwise 127.0.0.1 only |
| `--root <folder>` | the folder of `KinectBridge.exe` when it holds `kinect_live.html`, else the folder above it | folder of the page and its files |
| `--kinect` | off | turn the Kinect on at start |
| `--demo` | off | start in demo mode |

The trainer starts the bridge as `bin\KinectBridge.exe --port 18500 --kinect`, and the camera service reads the colour
picture from port 18500 by default. `Start Kinect Live.cmd` always opens port 18492; with another `--port`, open
`http://127.0.0.1:<port>/` by hand.

Ports:

| Port | Protocol | Use |
|---|---|---|
| 18492, or `--port` (18500 when the trainer starts it) | HTTP and WebSocket | the page, the colour picture and the body stream |
| 9302 on 127.0.0.1 | UDP out | the followed person's joints to the camera service, as `{"t", "id", "j"}` |

## HTTP endpoints

Only GET is served; other methods get 405.

| Method | Path | What it does |
|---|---|---|
| GET | `/` | `kinect_live.html` |
| GET | `/<file>` | a file under the web root (`.html`, `.js`, `.css`, `.json`, `.svg`, `.png`, `.ico`, `.glb`) |
| GET | `/color.jpg?w=<px>&q=<quality>` | the latest colour frame as a JPEG, unmirrored (full 1920 wide without `w`, quality 30 to 95, 80 by default); headers `X-Frame`, `X-Age-Ms`, `X-Mirrored-Raw`; 503 while the Kinect is off or has no picture |
| GET | `/color.raw?after=<frame>` | the colour frame as the Kinect gives it, YUY2 at 2 bytes a pixel; with `after`, waits up to 300 ms for a newer frame; headers `X-Frame`, `X-Age-Ms`, `X-Width`, `X-Height`, `X-Format`, `X-Mirrored-Raw`, `X-Yuv-Range` |
| GET | `/color.json?w=<px>` | the colour camera's lens at that width (`fx`, `fy`, `cx`, `cy`, `k1`, `k2`, `camera_from_kinect_m` and fit errors) and its state (`available`, `mode`, `fps`, `age_ms`, `exposure_ms`, `gain`) |
| GET (WebSocket) | any path, e.g. `/ws` | the body stream (below) |

WebSocket messages, JSON text:

- from the bridge: `{"type": "status", "mode", "available", "fps", "bodies", "clients", "note"}` and
  `{"type": "frame", "src", "t", "floor", "main", "bodies": [{"id", "j"}]}`, where `j` holds 25 joints as x, y, z in
  metres (Kinect camera space) and the tracking state (0 not tracked, 1 inferred, 2 tracked), and `floor` is the
  Kinect's floor plane;
- to the bridge: `kinect`, `demo`, `off` or `status`, as a bare word or as `{"cmd": "kinect"}`.

A WebSocket is accepted only from the bridge's own page (`http://127.0.0.1:<port>`, `http://localhost:<port>`) or a
page opened from disk; with `--lan`, from any `http://` page on that port.

## Configuration

- No settings files.
- `KINECTSDK20_DIR` (set by the SDK installer) tells `build.cmd` where `Microsoft.Kinect.dll` is.
- `kinect_live.html?bridge=<host>:<port>` connects the page to a bridge other than the one that served it.
- The page reads the camera service at `http://127.0.0.1:8444` (`/state`, `/wanted`) and the skeleton service at
  `http://127.0.0.1:8452/bodies`. It keeps the last view chosen in the browser's local storage.

## Files

| File | What it is |
|---|---|
| `KinectBridge.cs` | the bridge (C#, Kinect for Windows SDK 2.0) |
| `build.cmd` | builds `bin\KinectBridge.exe` |
| `Start Kinect Live.cmd` | builds when needed, starts the bridge and opens the page |
| `kinect_live.html` | the live page |
| `template_poses.js` | template subjects and the avatar checks |
| `assets/worker.glb` | the worker avatar of the 3D views |

## Tests

There are no automated tests. `template_poses.js` adds checks to the page; open it, switch to **4 views**, and run them
in the browser's console:

| Check | What it does |
|---|---|
| `await __motionTest(30)` | plays a moving template subject for 30 s and reports how each avatar follows it |
| `await __liveCheck(30)` | the same measures on the live bodies for 30 s |
| `await __replayCheck(url, 0.5)` | the same on a recording of the skeleton service's `/bodies` answers (JSON lines) at `url` |
| `__avatarCheck(view, body)` | one avatar against its body: kneecaps, soles, arm roll, chest and the largest bone angle |

## Licence

All rights reserved. See LICENSE.md.
