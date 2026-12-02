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

This repository hosts **downloads and release notes only**. Industrial OPC Bridge is free to use, including commercially.

## Download

Get `industrial-opc-bridge-<version>-x86.zip` from **[Releases](https://github.com/AnatoliiRavkov/industrial-opc-bridge/releases/latest)**, unpack it to any folder and run `ModbusOpcServer.exe`: there is nothing to install. It runs on 32- and 64-bit Windows 7 SP1, 8.1, 10 and 11 with .NET Framework 4.8 (built into Windows 10 and 11). The Windows service needs administrator rights. Every release lists the SHA-256 checksum; the archive includes THIRD-PARTY-NOTICES.txt with the licenses of third-party components. The IEC 61850 (MMS) driver is not part of the published builds.

## What it does

- Modbus TCP, RTU and ASCII; Siemens S7-200…1500 (DB, I, Q, M) and the built-in OPC UA server of S7-1200/1500 with encryption and subscriptions
- Allen-Bradley CompactLogix and ControlLogix over EtherNet/IP; Beckhoff TwinCAT over ADS; Omron FINS/UDP; Mitsubishi MC/SLMP; BACnet/IP with device discovery
- Reading IEC 60870-5-104, wired M-Bus through a TCP gateway and DLMS/COSEM electricity meters by OBIS, including Profile Generic archives and HDLC over a COM port
- Tags of several devices on one OPC UA endpoint, with quality and timestamps
- Tag tables with an address builder, paste from Excel, CSV and TIA Portal PLC tag import
- A local mode or a network mode with Basic256Sha256 encryption and trusted certificates; writes only to permitted tags
- A connection test before start, per-device diagnostics and installation as a Windows service with autostart

## Feedback

Found a bug or missing a feature? Open an **[issue](https://github.com/AnatoliiRavkov/industrial-opc-bridge/issues)** with the version, what you did and what happened.

## All Scadora repositories

| | What it is |
| --- | --- |
| **[Scadora](https://github.com/AnatoliiRavkov/scadora-releases)** | Free SCADA and HMI for Windows: screen editor, PLC drivers, alarms, trends, web HMI |
| **[Modbus Tools](https://github.com/AnatoliiRavkov/modbus-tools)** | Modbus master: poll and write devices over TCP, RTU and ASCII |
| **[Modbus Simulator](https://github.com/AnatoliiRavkov/modbus-simulator)** | Modbus slave simulator: test a SCADA or a master without hardware |
| **[Industrial OPC Bridge](https://github.com/AnatoliiRavkov/industrial-opc-bridge)** (this one) | OPC UA server for Modbus, Siemens S7, Omron, Mitsubishi, IEC 104, M-Bus and DLMS devices |

All tools: **[scadora.app/tools](https://scadora.app/tools/)**.

---

## На русском

**Industrial OPC Bridge** — бесплатный OPC UA-сервер для Windows 7–11: опрашивает контроллеры и счётчики по Modbus, Siemens S7 и OPC UA, Allen-Bradley EtherNet/IP, Beckhoff ADS, Omron FINS, Mitsubishi MC, BACnet/IP, МЭК 104, M-Bus и DLMS и отдаёт теги любой SCADA или OPC UA-клиенту. Установка не нужна. Здесь лежат только файлы для скачивания и описания версий.

- **Скачать:** [последняя версия](https://github.com/AnatoliiRavkov/industrial-opc-bridge/releases/latest), страница на сайте — [scadora.app/ru/tools/opc-bridge/](https://scadora.app/ru/tools/opc-bridge/).
- **Ошибки и пожелания:** [Issues](https://github.com/AnatoliiRavkov/industrial-opc-bridge/issues), можно на русском.
- **Другие программы:** [Scadora](https://github.com/AnatoliiRavkov/scadora-releases) (SCADA и HMI), [Modbus Tools](https://github.com/AnatoliiRavkov/modbus-tools), [Modbus Simulator](https://github.com/AnatoliiRavkov/modbus-simulator).
