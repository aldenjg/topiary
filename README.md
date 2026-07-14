# Topiary - Hybrid Windows Disk Space Analyzer

[![CI](https://github.com/aldenjg/topiary/actions/workflows/ci.yml/badge.svg)](https://github.com/aldenjg/topiary/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4)](https://dotnet.microsoft.com/)
[![React 19](https://img.shields.io/badge/React-19-61DAFB)](https://react.dev/)

**Modern disk space analysis with lightning-fast Win32 scanning and responsive React UI**

Topiary is a high-performance disk space analyzer that combines a C#/.NET 8 Win32 scanning engine with a modern React frontend, hosted in a WPF WebView2 hybrid application. It delivers WizTree-level performance while maintaining a beautiful, responsive user interface.

## Key Features

- ** MFT Fast Scan**: Reads the NTFS Master File Table directly (the WizTree technique) — entire drives in seconds when running as administrator
- ** Win32 Fallback Scanning**: FindFirstFileEx with FIND_FIRST_EX_LARGE_FETCH parallel walking for non-NTFS volumes or non-elevated runs
- ** Modern UI**: React + TypeScript + Tailwind CSS + shadcn/ui components with beautiful gradients and animations
- ** Hybrid Architecture**: WebView2 bridge enabling seamless C# ↔ JavaScript communication
- ** AI-Powered Insights**: OpenAI API integration for intelligent cleanup recommendations and storage optimization
- ** Real-Time Progress**: Live scanning progress with files/sec metrics and instant updates
- ** Smart Analysis**: Top folders, file type breakdown, and AI-generated space optimization tips
- ** Instant Cancellation**: Cancel scans immediately with proper cleanup
- ** Privacy-First**: AI insights use aggregated statistics only, never raw file paths

## Architecture Overview

```
┌─────────────────┐    ┌─────────────────┐    ┌─────────────────┐
│  Topiary.UI     │    │ Topiary.Desktop │    │ Topiary.Engine  │
│                 │    │                 │    │                 │
│ React + Vite    │◄──►│ WPF + WebView2  │◄──►│ Win32 Scanner   │
│ TypeScript      │    │ Message Bridge  │    │ C#/.NET 8       │
│ Tailwind CSS    │    │ JSON Messages   │    │ Parallel BFS    │
│ Zustand Store   │    │ Timer Progress  │    │ Batched Results │
└─────────────────┘    └─────────────────┘    └─────────────────┘
```

### Component Breakdown

#### **Topiary.Engine** (C#/.NET 8 Class Library)
- `IScanEngine` interface for pluggable scanning backends
- `MftScanEngine` reads the raw NTFS Master File Table (requires admin; auto-selected when available)
- `Win32WalkerEngine` with FindFirstFileEx + FIND_FIRST_EX_LARGE_FETCH as the universal fallback
- Parallel breadth-first search using System.Threading.Channels
- Batched results emitted every 50-100ms or 10k items
- Thread-safe aggregation with bounded memory usage
- Built-in exclusions: WinSxS, Package Cache, .git, node_modules, %TEMP%

#### **Topiary.Desktop** (C#/.NET 8 WPF Application)
- WebView2 host serving React UI from local disk
- JSON message bridge for C# ↔ Web communication
- Throttled progress updates (≤10 messages/sec)
- Explorer integration for opening paths
- Automatic UI discovery (development/production modes)

#### **Topiary.UI** (React + TypeScript + Vite)
- Modern component architecture with Tailwind CSS
- Zustand state management with WebView2 bridge
- shadcn/ui component library for consistent design
- Real-time progress tracking and cancellation support
- AI insights cards based on aggregated scan data

##  Prerequisites

- **Windows 10/11** (WebView2 runtime)
- **.NET 8 SDK**
- **Node.js 18+** (for UI development)
- **Visual Studio 2022** or **VS Code** (recommended)
- **OpenAI API Key** (optional, for AI insights - set `OPENAI_API_KEY` environment variable)

##  Quick Start

### Build and Run

```bash
# 1. Clone and build the solution
git clone <repository-url>
cd topiary
dotnet restore
dotnet build

# 2. Build the React UI
cd Topiary.UI
npm install
npm run build

# 3. Run the application
cd ../Topiary.Desktop
dotnet run
```

### Development Mode

```bash
# Terminal 1: Start React dev server
cd Topiary.UI
npm run dev

# Terminal 2: Run WPF host (will auto-detect dev server)
cd Topiary.Desktop
dotnet run
```

## Performance Benchmarks

| Metric | Traditional .NET | **Win32 Walker** | **MFT Fast Scan** |
|--------|------------------|------------------|-------------------|
| **C:\\ Scan (~400GB, 1.6M files)** | 5-10 min | **~60-90s** | **seconds** |
| **Kernel calls** | 1+ per file | 1 per directory | **~1 per 4MB of MFT** |
| **Requires admin** | No | No | Yes (auto-fallback if not) |
| **Volume support** | Any | Any | NTFS only |
| **Cancellation** | 5-10s delay | **Instant** | **Instant** |

The engine is selected automatically per scan: MFT when the volume is NTFS and the
process is elevated, Win32 walker otherwise. The active engine is shown in the UI
while scanning.

## Testing

```bash
# Run unit tests
dotnet test

# Test coverage includes:
# - ScanRequest/ScanBatch record validation
# - Win32WalkerEngine error handling
# - Message serialization contracts
# - AI insights generation logic
```

## Project Structure

```
topiary/
├── Topiary.Engine/              # C# scanning engine
│   ├── IScanEngine.cs           # Scanner interface
│   ├── Win32WalkerEngine.cs     # Win32 implementation
│   ├── Win32.cs                 # P/Invoke definitions
│   └── Topiary.Engine.csproj
├── Topiary.Desktop/             # WPF WebView2 host
│   ├── MainWindow.xaml          # WebView2 container
│   ├── MainWindow.xaml.cs       # Message bridge
│   ├── Messages.cs              # JSON contracts
│   └── Topiary.Desktop.csproj
├── Topiary.UI/                  # React frontend
│   ├── src/
│   │   ├── components/          # React components
│   │   │   ├── Dashboard.tsx    # Main scan interface
│   │   │   ├── AIInsights.tsx   # Smart recommendations
│   │   │   └── ui/              # shadcn/ui components
│   │   ├── store.ts             # Zustand state management
│   │   ├── types.ts             # TypeScript definitions
│   │   └── utils.ts             # WebView2 bridge helpers
│   ├── package.json
│   └── vite.config.ts
├── Topiary.Engine.Tests/        # Unit tests
└── README.md
```

## Building the Installer

A distributable Windows installer (self-contained — no .NET install required, WebView2 runtime auto-installed if missing) can be built with [Inno Setup 6](https://jrsoftware.org/isinfo.php):

```powershell
cd installer
.\build-installer.ps1 -Version 1.0.0
# -> installer\output\TopiarySetup-1.0.0.exe
```

### Releasing

Releases are automated: pushing a version tag builds the installer in CI and publishes it as the latest GitHub Release.

```bash
git tag v1.0.0
git push origin v1.0.0
```

## AI-Powered Insights

Topiary uses the OpenAI Responses API with strict structured outputs (GPT-5.6 Luna by default) to provide intelligent cleanup recommendations by analyzing aggregated scan data:

- **Grounded Recommendations**: Every insight cites real folders, sizes, and file types from your scan
- **Concrete Next Steps**: Each suggestion names the specific tool or command (Storage Sense, DISM, PatchCleaner, WSL disk compaction, etc.)
- **One-Click Navigation**: Insights tied to a folder open it directly in Explorer
- **Priority-Based**: High/medium/low priority insights with conservative savings estimates
- **Drive-Aware**: Recommendations account for how much free space is left on the drive

**Privacy**: AI insights use only aggregated statistics (file counts, sizes, extensions, folder paths) - never individual file names or content. All analysis is done through OpenAI's API with privacy-first design.

**Setup**: After your first scan, the Cleanup suggestions panel asks for your OpenAI API key — paste it once and it is stored encrypted with Windows DPAPI (tied to your Windows account, never written to disk in plaintext) in `%APPDATA%\Topiary\settings.json`. The app works fine without a key; suggestions are simply unavailable.

For developers: the `OPENAI_API_KEY` environment variable overrides the stored key, and `TOPIARY_OPENAI_MODEL` overrides the default model.

## Configuration

### Scan Exclusions

Default exclusions (configured in `Win32WalkerEngine.cs`):
- `WinSxS`, `Package Cache` (Windows system)
- `.git`, `node_modules` (Development)
- `$Recycle.Bin`, `System Volume Information` (System)
- `%TEMP%`, `%LOCALAPPDATA%\\Temp` (Temporary files)

### Performance Tuning

```csharp
// Customize scanning behavior
var engine = new Win32WalkerEngine(
    maxConcurrency: Environment.ProcessorCount,     // Parallel tasks
    batchInterval: TimeSpan.FromMilliseconds(100),  // Progress frequency
    batchSize: 10000                                // Items per batch
);
```

## Known Limitations

- **Windows Only**: raw NTFS access and Win32 FindFirstFileEx require Windows
- **MFT scan needs admin**: the app requests elevation (`highestAvailable`); without it, scans use the slower Win32 walker
- **WebView2 Dependency**: Requires WebView2 runtime (bundled with Windows 11)
- **Memory Scaling**: MFT scans hold per-record metadata in memory (~100-300MB for multi-million-file volumes)

## Future Enhancements

- **Explorer Drill-Down**: Virtual directory tree with on-demand loading
- **Export Functionality**: Save results to CSV/JSON/PDF formats
- **Inno Setup Installer**: One-click deployment with WebView2 runtime
- **Multi-Drive Scanning**: Parallel scanning of multiple volumes
- **Cloud Integration**: Export large files to cloud storage services

## Contributing

1. Fork the repository
2. Create a feature branch (`git checkout -b feature/amazing-feature`)
3. Commit your changes (`git commit -m 'Add amazing feature'`)
4. Push to the branch (`git push origin feature/amazing-feature`)
5. Open a Pull Request

### Development Guidelines

- Follow C# coding conventions and nullable reference types
- Use `ConfigureAwait(false)` for library code
- Write unit tests for new engine features
- Update TypeScript types for UI changes
- Test on Windows 10/11 with various drive sizes

## License

This project is licensed under the MIT License - see the [LICENSE](LICENSE) file for details.