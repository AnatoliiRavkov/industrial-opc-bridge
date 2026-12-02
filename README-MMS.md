# Industrial OPC Bridge 0.1.54 with IEC 61850 MMS

This source bundle corresponds to the x86 MMS edition. The combined distribution is provided under GPL-3.0-or-later (COPYING). The bridge source originally released under Apache-2.0 retains that license (LICENSE). Third-party terms, including the terms of the native library, are in THIRD-PARTY-NOTICES.txt and the upstream source tree.

The complete libiec61850 1.6.1 source is in third-party/libiec61850-1.6.1. The accompanying patch documents the Windows import-library output-directory change already applied to that tree.

Open an x86 Native Tools Command Prompt for Visual Studio with the C++ workload, CMake and Ninja on PATH, and .NET 10 SDK installed. Run build-mms.cmd from this directory. The x86 bridge and iec61850.dll will be in target/bridge. The native test server is built under target/native/examples/server_example_basic_io. Other bridge features and the Modbus demo are described in README.md.

GitHub Actions builds and tests the mms-gpl branch and attaches artifacts to each run. Pushing a new v<version>-mms tag publishes the verified artifacts as a separate release. The tag version must match the BridgeMms version in ModbusOpcServer.csproj. The test fixture has a separate patch that limits its listener to loopback and enables data-change reports on Measurements01.
