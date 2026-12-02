# File Sender

Direct file transfer between Windows and Android devices on the same local Wi-Fi/LAN. Both apps include Send and Download tabs. Devices discover active shares over UDP and transfer files directly over HTTP; file contents do not pass through a cloud service.

## Sharing lifetime

A share remains open for at least 30 seconds. Devices that discover it are tracked until they finish downloading; the share remains open after 30 seconds while any discovered device has not completed. You can also stop sharing manually.

## Network

Both devices must be on the same local network, and device-to-device traffic must be allowed. Discovery uses UDP port 41732 and transfers use TCP port 41733. Windows may ask to allow access on a Private network. Guest Wi-Fi and some corporate networks block peer traffic.

## Build

Windows: .NET 8 SDK. Run `dotnet publish LanDrop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true`.

Android: Android SDK command-line tools, platform 35, build-tools 35.0.0, JDK 21. Run `android/build.ps1` with `ANDROID_SDK_ROOT` set.
