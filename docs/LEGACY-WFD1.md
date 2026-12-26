# Legacy original EleksWFD (WFD1)

The initial offline monitor used the original WFD1 USB serial protocol.
It is included for historical/reference use and shares the hardware metric
sampler with the WFD2 implementation. It is **not compatible with the
confirmed WFD2**; the WFD1 service installer refuses the native Espressif
USB Serial/JTAG interface VID_303A:PID_1001.

The historical installer, vendor block and social-config scripts target
EleksWFD v3.1. They are not needed for WFD2. They never launch a vendor
binary. Review/verify the vendor path and hardware model before use.

The original protocol used a 115200 baud, 8N1 CH340/CH341 connection and
the CPU/GPU/RAM packet `EB AA CPU GPU RAM 00 00 00 00` with 0–20 bar
levels. Reference: https://github.com/bstag/elekswfd-custom-firmware/blob/main/PROTOCOL.md

The legacy weather ticker uses a different display mechanism. It is not
the WFD2 weather matrix, and should never be applied to WFD2.

Run the legacy protection script only if retaining the original vendor
package and wishing to block it:

```powershell
powershell.exe -ExecutionPolicy Bypass -File .\Protect-Vendor.ps1 -VendorPath "C:\path\to\legacy-vendor-package"
```

For the actual WFD2, follow the main README.
