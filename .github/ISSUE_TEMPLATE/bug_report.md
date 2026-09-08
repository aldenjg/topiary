---
name: Bug report
about: Something in Topiary behaves incorrectly
title: ''
labels: bug
assignees: ''

---

**What happened**
A clear description of the problem.

**What you expected instead**

**Steps to reproduce**
1. …
2. …
3. …

**Screenshots**
If the problem is visual, a screenshot usually says it faster than a paragraph.

## If the numbers look wrong

Topiary reports two different sizes and tells you what a scan did not cover, so
these details usually identify the cause immediately:

- **Which size basis was selected?** `Size on disk` or `Size` (top-right toggle)
- **Which engine ran?** Shown in the header — `Fast scan` or `Standard scan`
- **What did the coverage line say?** The "This is a partial measurement" panel,
  verbatim if it appeared
- **What do you believe the correct number is, and where does it come from?**
  (Explorer's folder properties, `Get-ChildItem`, another tool…)

Note that *Size* and *Size on disk* legitimately differ, sometimes by a lot — see
[docs/MEASUREMENT.md](../../docs/MEASUREMENT.md) before filing.

## Environment

Topiary is Windows-only.

- **Windows version**: (e.g. Windows 11 23H2, build 22631)
- **Topiary version**: Settings → bottom of the dialog
- **Volume**: filesystem and size (e.g. NTFS, 1 TB) — was it a network drive?
- **Installed from**: the installer, or built from source?

**Support information (optional but helpful)**
Settings → *Export support information* writes a plain-text file locally with the
app and Windows versions, drive layout, this session's scan totals and recent log
lines. Please read it before attaching — it contains the paths you scanned.

**Anything else**
