<h1 align="center">Industrial OPC Bridge</h1>

<p align="center">
  <b>Free OPC UA server for PLCs and meters on Windows 7–11</b><br>
  Polls Modbus, Siemens S7 and OPC UA, Allen-Bradley EtherNet/IP, Beckhoff ADS, Omron FINS, Mitsubishi MC/SLMP, BACnet/IP, IEC 104, M-Bus and DLMS devices and publishes their tags to any SCADA or OPC UA client.
</p>

<p align="center">
  <a href="https://github.com/AnatoliiRavkov/industrial-opc-bridge/releases/latest"><img src="https://img.shields.io/github/v/release/AnatoliiRavkov/industrial-opc-bridge?label=version" alt="Latest version"></a>
  <a href="https://github.com/AnatoliiRavkov/industrial-opc-bridge/releases"><img src="https://img.shields.io/github/downloads/AnatoliiRavkov/industrial-opc-bridge/total?label=downloads" alt="Downloads"></a>
  <img src="https://img.shields.io/badge/platform-Windows%207%E2%80%9311-0e7490" alt="Platform">
  <img src="https://img.shields.io/badge/price-free-3C9A5F" alt="Free">
</p>

<p align="center">
  <a href="https://scadora.app/tools/opc-bridge/"><b>Website</b></a> ·
  <a href="https://github.com/AnatoliiRavkov/industrial-opc-bridge/releases/latest"><b>Download</b></a> ·
  <a href="#на-русском"><b>На русском</b></a>
</p>

![Industrial OPC Bridge](docs/opc-bridge.png)

Starting with version 0.1.53, Industrial OPC Bridge source code is available under [Apache-2.0](LICENSE).

## Choose a download

- [Standard Windows x86 edition](https://github.com/AnatoliiRavkov/industrial-opc-bridge/releases/latest) covers the standard drivers and OPC UA.
- [IEC 61850 MMS Windows x86 edition](https://github.com/AnatoliiRavkov/industrial-opc-bridge/releases/tag/v0.1.70-mms) adds MMS. The download includes the corresponding source under GPL-3.0-or-later. New MMS releases are listed on the [releases page](https://github.com/AnatoliiRavkov/industrial-opc-bridge/releases).
- Both downloads run without Python. Open the ZIP and run ModbusOpcServer.exe.

## Download

Get `industrial-opc-bridge-<version>-x86.zip` from **[Releases](https://github.com/AnatoliiRavkov/industrial-opc-bridge/releases/latest)**, unpack it to any folder and run `ModbusOpcServer.exe`: there is nothing to install. It runs on 32- and 64-bit Windows 7 SP1, 8.1, 10 and 11 with .NET Framework 4.8 (built into Windows 10 and 11). The Windows service needs administrator rights. Every release lists the SHA-256 checksum; the archive includes THIRD-PARTY-NOTICES.txt with the licenses of third-party components. The IEC 61850 (MMS) driver is in the separate MMS edition, see [Choose a download](#choose-a-download).

## What it does

- Modbus TCP, RTU and ASCII; Siemens S7-200…1500 (DB, I, Q, M) and the built-in OPC UA server of S7-1200/1500 with encryption and subscriptions
- Allen-Bradley CompactLogix and ControlLogix over EtherNet/IP; Beckhoff TwinCAT over ADS; Omron FINS/UDP; Mitsubishi MC/SLMP; BACnet/IP with device discovery
- Reading IEC 60870-5-104, wired M-Bus through a TCP gateway and DLMS/COSEM electricity meters by OBIS, including Profile Generic archives and HDLC over a COM port
- Tags of several devices on one OPC UA endpoint, with quality and timestamps
- Tag group wizards for Modbus (TCP, RTU, ASCII), Siemens S7 and Siemens OPC UA: preview, overlap check and test read before the tags are added
- Import of global DBs from TIA Portal XML and comparison of a DB with a newer export
- Tag tables with an address builder, paste from Excel, CSV and TIA Portal PLC tag import
- Per-tag settings: scan interval, scaling with an engineering unit, deadband and write verification by readback
- Device counters and tag quality in the `_System` folder of the OPC UA server
- A local mode or a network mode with Basic256Sha256 encryption and trusted certificates; writes only to permitted tags
- Calculated tags and formulas across devices, high and low limits with hysteresis, alarm acknowledgement
- A value archive with charts, period comparison, Excel and PNG export; the archive of calculated tags, previous runs of the same project included, is readable over OPC UA (HistoryRead, and ReadProcessed with Minimum, Maximum, Average and Range)
- A backup connection to a device with automatic read failover; OPC UA client login with per-user rights to devices and tag tables
- A Windows service monitor, connection reports and an OPC UA client monitor
- Deadband and scan interval changes without stopping the server, the share of successful reads for every tag
- A connection test before start, per-device diagnostics and installation as a Windows service with autostart

## First run with Modbus Simulator

1. Start Modbus Simulator separately. Set Modbus TCP to loopback `127.0.0.1`, port `1502`, and enable station `1`. Click Apply if you changed simulator settings.
2. In the bridge, use **Project → Open** and select [modbus-simulator-demo.xml](examples/modbus-simulator-demo.xml).
3. Select **Test connection** to read the demonstration holding register at zero-based address `0`.
4. Start the OPC UA server and connect an OPC UA client to `opc.tcp://127.0.0.1:4841/Modbus`. Browse for `Demo_Modbus.TestRegister`.
5. Write a UInt16 test value and confirm it in Modbus Simulator. The demo is configured for local access and its test tag is writable.

For Siemens OPC UA, **Test connection** reports the step that failed. Use **Find objects** for drivers that expose a browsable address space.

## Build on Windows

Install the .NET 10 SDK, .NET Framework 4.8, and Python 3.11 or later. From the repository root run:

```powershell
dotnet restore opc-server/ModbusOpcServer.csproj
dotnet build opc-server/ModbusOpcServer.csproj -c Release --no-restore
py -3 release-notices.py --bridge-only
```

Find the x86 ZIP and SHA-256 manifest in `target/release/bridge-<version>/`. The packager reads the restored NuGet graph and downloads upstream license texts when needed. The Windows workflow builds and checks the release archive from a clean checkout.

## Feedback

Found a bug or missing a feature? Open an **[issue](https://github.com/AnatoliiRavkov/industrial-opc-bridge/issues)** with the version, what you did and what happened.

## All Scadora repositories

| | What it is |
| --- | --- |
| **[Scadora](https://github.com/AnatoliiRavkov/scadora-releases)** | Free SCADA and HMI for Windows: screen editor, PLC drivers, alarms, trends, web HMI |
| **[Modbus Tools](https://github.com/AnatoliiRavkov/modbus-tools)** | Modbus master: poll and write devices over TCP, RTU and ASCII |
| **[Modbus Simulator](https://github.com/AnatoliiRavkov/modbus-simulator)** | Modbus slave simulator: test a SCADA or a master without hardware |
| **[Industrial OPC Bridge](https://github.com/AnatoliiRavkov/industrial-opc-bridge)** (this one) | OPC UA server for Modbus, Siemens S7, Omron, Mitsubishi, IEC 104, M-Bus and DLMS devices |
| **[Scadora OPC UA Client](https://github.com/AnatoliiRavkov/scadora-opc-ua-client)** | OPC UA client: browse, monitor, chart and write tags of any OPC UA server |
| **[Scadora BACnet Explorer](https://github.com/AnatoliiRavkov/scadora-bacnet-explorer)** | BACnet/IP explorer: find controllers, read objects, check command priorities and schedules |
| **[Scadora Meter Tools](https://github.com/AnatoliiRavkov/scadora-meter-tools)** | Meter reader for M-Bus and DLMS/COSEM, Wireless M-Bus telegram decoder |
| **[Scadora Alarm Notifier](https://github.com/AnatoliiRavkov/scadora-alarm-notifier)** | Alarm messages from Modbus TCP and OPC UA tags to Telegram, e-mail and webhooks |
| **[Scadora Protocol Gateway](https://github.com/AnatoliiRavkov/scadora-protocol-gateway)** | Modbus TCP/RTU gateway: serve Siemens S7, OPC UA and RTU data to Modbus clients |
| **[Scadora Modbus TCP Analyzer](https://github.com/AnatoliiRavkov/scadora-modbus-tcp-analyzer)** | Modbus TCP capture analyzer: requests, replies, latency, timeouts and a register map from PCAP files |
| **[Scadora S7 Tools](https://github.com/AnatoliiRavkov/scadora-s7-tools)** | Siemens S7 watch table: read, chart and write tags without TIA Portal |
| **[Scadora Serial Terminal](https://github.com/AnatoliiRavkov/scadora-serial-terminal)** | COM port terminal with HEX, ASCII and Modbus RTU decoding |
| **[Scadora Data Logger](https://github.com/AnatoliiRavkov/scadora-data-logger)** | Modbus TCP, OPC UA and Siemens S7 logger to SQLite and PostgreSQL |
| **[Scadora Suite](https://github.com/AnatoliiRavkov/scadora-suite)** | All twelve tools in one archive, started from one window |

All tools: **[scadora.app/tools](https://scadora.app/tools/)**.

---

## На русском

**Industrial OPC Bridge** — бесплатный OPC UA-сервер для Windows 7–11: опрашивает контроллеры и счётчики по Modbus, Siemens S7 и OPC UA, Allen-Bradley EtherNet/IP, Beckhoff ADS, Omron FINS, Mitsubishi MC, BACnet/IP, МЭК 104, M-Bus и DLMS и отдаёт теги любой SCADA или OPC UA-клиенту. Установка не нужна. Начиная с версии 0.1.53 исходный код доступен под лицензией [Apache-2.0](LICENSE).

- **Скачать:** [последняя версия](https://github.com/AnatoliiRavkov/industrial-opc-bridge/releases/latest), страница на сайте — [scadora.app/ru/tools/opc-bridge/](https://scadora.app/ru/tools/opc-bridge/).
- **С драйвером МЭК 61850 (MMS):** [отдельная сборка](https://github.com/AnatoliiRavkov/industrial-opc-bridge/releases/tag/v0.1.70-mms) под GPL-3.0, исходный код — в архиве.
- **Ошибки и пожелания:** [Issues](https://github.com/AnatoliiRavkov/industrial-opc-bridge/issues), можно на русском.
- **Другие программы:** [Scadora](https://github.com/AnatoliiRavkov/scadora-releases) (SCADA и HMI), [Modbus Tools](https://github.com/AnatoliiRavkov/modbus-tools), [Modbus Simulator](https://github.com/AnatoliiRavkov/modbus-simulator), [Scadora OPC UA Client](https://github.com/AnatoliiRavkov/scadora-opc-ua-client), [все инструменты](https://scadora.app/ru/tools/).
