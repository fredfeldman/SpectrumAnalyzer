# Spectrum Analyzer

A spectrum analyzer for Windows that uses the radios you have. Receive only: it never transmits.

![The FM band on the simulated radio](docs/fm-band.png)

| Device | Range | Tested on hardware | Whole range takes |
|---|---|---|---|
| HackRF One | 1 MHz – 6 GHz | Yes | 0.74 s, swept by its firmware |
| bladeRF 2.0 micro | 70 MHz – 6 GHz | Yes | 4.4 s in a USB 3 port, about 25 s at USB 2 speed (estimated) |
| SDRplay RSP | 1 kHz – 2 GHz | Yes, RSPdx-R2 | 8 s or more |
| RTL-SDR | 24 MHz – 1.766 GHz, by tuner; Blog V4 from 500 kHz | **No**: only against a stand-in for its library | – |
| Airspy R2, Mini | 24 MHz – 1.75 GHz | **No**: only against a stand-in for its library | – |
| Airspy HF+ | 9 kHz – 31 MHz, 60 – 260 MHz | **No**: only against a stand-in for its library | – |
| tinySA, tinySA Ultra | By model | **No**: only against a simulated device | – |
| Simulated radio | 1 MHz – 6 GHz | – | 0.7 s |

## Build and run

Needs Windows x64, the .NET 10 SDK, and [RadioLibrary](https://github.com/fredfeldman/RadioLibrary) in a folder beside this one (`Directory.Build.props` has the path). [UILibrary](https://github.com/fredfeldman/UILibrary) 0.17.0 comes along as packages, in `packages`.

```powershell
dotnet run --project src/SpectrumAnalyzer.App
```

- **HackRF**: works as it is. `hackrf.dll` comes along, see [native/hackrf](native/hackrf/README.md).
- **bladeRF**: install the bladeRF software of Nuand. Use a USB 3 port.
- **SDRplay**: install the SDRplay API 3.
- **RTL-SDR**: needs `rtlsdr.dll`, and the WinUSB driver, which [Zadig](https://zadig.akeo.ie) installs. HF by direct sampling is not supported. Tuners with a hole in their range (E4000, FC2580) are used on the larger side of it only.
- **Airspy**: needs `airspy.dll` for R2 and Mini, `airspyhf.dll` for HF+.
- The libraries of RTL-SDR and Airspy do not come along. They are found when SDRangel is installed, or on the `PATH`. Or put them, with the libraries they need, in `native\rtlsdr` and `native\airspy` beside the program. All must be 64-bit.
- **tinySA**: plug it in. It is found as a serial port.

## Use

- Click the spectrum to move the chosen marker, right-click for another one. F5 runs and stops, Ctrl+P finds the peak, Ctrl+N the next one.
- Drag across the spectrum or the waterfall to zoom: that range is swept with more detail. Alt+Left goes back, Esc gives up while you drag.
- The wheel zooms into the trace you have, and Shift with a drag moves it. *Sweep this view* then measures only that part, with more detail.
- Spans that fit beside the spike in the middle of the receiver are seen in real time. Wider ones are put together from tunings that leave the spike out. *Full bandwidth without gaps* sees all at once, with the spike.
- *Steady the trace* takes flicker out of the drawn trace and its holds. The marker table, channel power, the waterfall and CSV files keep the true levels.
- **Levels are in dBFS, not dBm**, except with a tinySA. For dBm, measure a known signal and set *Level offset*. It holds for that frequency and gain only.
- *Bursts* lists signals that come and go, by frequency on the left and one by one on the right: time, width, length, strength, and *Every* when they come regularly. Turn on *Log bursts*, with a span that the radio sees at once.
  Lengths are exact to a trace or two, about 30 ms each. A line on the left often is one sender, but several can share a frequency. It does not decode them. Clicks that fill the whole span are left out.
- *View*, *Theme* has eleven looks. *Spectrum* has black displays, for weak signals.
- When *Overload* shows, reduce the gain: an overloaded radio shows signals that are not there.

## Test

```powershell
dotnet test tests/SpectrumAnalyzer.Tests                   # needs no radio
dotnet run --project tools/HardwareCheck -- hackrf         # part of a name; none takes all radios
SpectrumAnalyzer.exe --snapshot <folder> [part of a name]  # pictures of the program at work
powershell -File tools\release.ps1                         # a zip in artifacts, for a PC without .NET
```

## Another radio

Implement `IIqRadio` for one that gives samples, or `IAnalyzerDevice` for one that gives finished traces, and add it to `DeviceCatalog`.

## License

GPL-3.0-or-later, as UILibrary is. The libraries in `native/hackrf` have their own licenses.
