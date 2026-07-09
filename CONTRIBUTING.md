# Contributing to Topiary

Thank you for considering contributing to Topiary! This document provides guidelines and information for contributors.

## Development Setup

### Prerequisites
- Windows 10/11 (the app is a WPF + WebView2 host)
- .NET 8.0 SDK or later
- Node.js 22+ (for the React UI; Vite 7 requires Node 20.19+ or 22.12+)
- Git
- Your favorite IDE (VS Code, Visual Studio, JetBrains Rider)

### Getting Started
1. Fork the repository
2. Clone your fork:
   ```bash
   git clone https://github.com/yourusername/topiary.git
   cd topiary
   ```
3. Restore dependencies:
   ```bash
   dotnet restore
   ```
4. Build the project:
   ```bash
   dotnet build
   ```
5. Build the React UI:
   ```bash
   cd Topiary.UI
   npm ci
   npm run build
   ```
6. Run the application:
   ```bash
   cd ..
   dotnet run --project Topiary.Desktop
   ```

## Code Style

- Follow standard C# conventions
- Use meaningful variable and method names
- Add XML documentation for public APIs
- Keep methods focused and small
- Use async/await for I/O operations

## Architecture Guidelines

- Keep the scanning engine (Topiary.Engine) free of UI dependencies
- Communicate between C# and the React UI only through the JSON message contracts in `Topiary.Desktop/Messages.cs` (mirrored in `Topiary.UI/src/types.ts`)
- Keep long-running work off the UI thread and support cancellation
- Follow the existing project structure
- Write responsive, non-blocking code

## Submitting Changes

1. Create a new branch for your feature/fix:
   ```bash
   git checkout -b feature/your-feature-name
   ```
2. Make your changes
3. Test your changes thoroughly
4. Commit with descriptive messages:
   ```bash
   git commit -m "Add feature: description of what you added"
   ```
5. Push to your fork:
   ```bash
   git push origin feature/your-feature-name
   ```
6. Create a Pull Request

## Pull Request Guidelines

- Provide a clear description of the changes
- Include screenshots for UI changes
- Ensure all builds pass
- Update documentation if needed
- Keep PRs focused and atomic

## Reporting Issues

- Use the appropriate issue template
- Provide clear reproduction steps
- Include system information
- Add screenshots for UI issues

## Code of Conduct

- Be respectful and inclusive
- Focus on constructive feedback
- Help maintain a welcoming community
- Follow GitHub's community guidelines

Thank you for contributing to Topiary! 🌳