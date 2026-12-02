# Industrial OPC Bridge

Industrial OPC Bridge is a Windows x86 application and service that exposes tags from multiple industrial devices over OPC UA. The project includes Modbus, Siemens S7 and OPC UA, EtherNet/IP, Beckhoff ADS, BACnet/IP, IEC-104, DLMS/COSEM, M-Bus, Omron FINS and Mitsubishi MC/SLMP. Driver capabilities vary. This edition includes IEC 61850 MMS.

## First run with Modbus Simulator

1. Start Modbus Simulator separately. Set Modbus TCP to loopback `127.0.0.1`, port `1502`, and enable station `1`. Click Apply if you changed simulator settings.
2. In the bridge, use **Project → Open** and select [modbus-simulator-demo.xml](examples/modbus-simulator-demo.xml).
3. Select **Test connection** to read the demonstration holding register at zero-based address `0`.
4. Start the OPC UA server and connect an OPC UA client to `opc.tcp://127.0.0.1:4841/Modbus`. Browse for `Demo_Modbus.TestRegister`.
5. Write a UInt16 test value and confirm it in Modbus Simulator. The demo is configured for local access and its test tag is writable.

For Siemens OPC UA, **Test connection** reports the step that failed. Use **Find objects** for drivers that expose a browsable address space.

## Build on Windows

See [README-MMS.md](README-MMS.md) for the x86 build and licensing instructions.
