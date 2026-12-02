# File Sender

Small Windows and Android app for direct file transfer on the same local Wi-Fi/LAN. Both apps have **Send** and **Download** tabs. Devices discover active shares over UDP and transfer files directly over HTTP; file contents do not pass through a cloud service.

## Sharing lifetime

Start sharing to announce the selected file. A share stays available for at least 30 seconds. A device that discovers it during that period is tracked until it completes a download; the share remains open after 30 seconds while any discovered device has not finished. Stop sharing is also available.

## Network

Both devices must be on the same local network, and the network must allow device-to-device traffic. Discovery uses UDP port **41732** and transfers use TCP port **41733**. Windows may ask for Local Network/Private network firewall access on first use. Guest Wi-Fi and some corporate networks block peer traffic.

## Build

Windows: .NET 8 SDK, `dotnet publish LanDrop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true`.

Android: Android SDK command-line tools, platform 35, build-tools 35.0.0, JDK 21, then run `android/build.ps1` with `ANDROID_SDK_ROOT` set.

## Android app

The Android source is a Java Activity using Android's file picker. Install the APK, allow local network access, leave the app open, then use **Download** to save an incoming file or **Send** to select and share a file.
