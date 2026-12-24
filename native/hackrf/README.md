# HackRF libraries (64-bit)

| File | From | License |
|---|---|---|
| `hackrf.dll` | libhackrf git-7047252, as built for SkyRoof's SoapySDR | BSD 3-clause |
| `libusb-1.0.dll` | HackRFTuner, version 1.0.23 | LGPL 2.1 |
| `pthreadVC2.dll` | HackRFTuner, pthreads-win32 2.9 | LGPL 2.1 |

`hackrf.dll` must have `hackrf_start_rx_sweep`. The copy in HackRFTuner (git-92ee144) does not have it, and then a HackRF with present
firmware sends no sweep. The texts of the licenses are in `NOTICES.txt` and `LGPL-2.1.txt`. You can replace each file with a build of your own.
