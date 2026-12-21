# PHOENIX — JAPANESE DARK: Creative Redesign

## Visual direction
The experimental interface uses a quieter graphite-and-steel foundation with a restrained ruby accent and warm ivory typography. Red is reserved for primary actions, important states and brand identity rather than being used as a glow around every surface.

## Interaction principles
- Preserve the touch-first layout and generous hit targets.
- Keep the cashier dashboard readable at 1366×768.
- Use clear hierarchy: brand and shift context first, schedule second, primary actions last.
- Prefer crisp borders and layered surfaces over large blurred shadows.
- Keep the same dark theme across login, orders, payment, reporting, settings and operational dialogs.

## Scope
This branch contains visual XAML and resource updates plus the hardware-specific receipt requirements in `docs/SAM4S-GIANT-100-PRINT-STANDARD.md`.
The print standard is a binding implementation specification, not a claim that the current print pipeline has already been refactored or physically validated.

## Receipt hardware boundary
- SAM4S GIANT-100 is the only target for kitchen and guest non-fiscal receipts.
- ATOL 77F remains the separate fiscal printer.
- Follow `docs/SAM4S-GIANT-100-PRINT-STANDARD.md` for the paper profile, printable width, driver/protocol constraints, receipt content and physical acceptance tests.
