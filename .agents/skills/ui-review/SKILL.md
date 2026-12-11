---
name: ui-review
description: Review the entire user interface by default for usability, visual design, accessibility, interaction, state accuracy, safety, performance, and implementation. Use a narrower scope only when the user explicitly requests one. Applies to any UI stack.
---

# UI Review

Use this skill to review user interfaces for clarity, truthfulness, accessibility, workflow safety, responsiveness, maintainability, and user-visible behavior.

This skill applies to any UI stack. Apply WPF/MVVM-specific checks only when the project profile or source code indicates WPF.

Do not edit UI code unless the user explicitly asks for fixes.

## Purpose

Determine whether the UI helps users understand:

- what they are looking at;
- what state the system is in;
- what they can safely do now;
- what will happen next;
- what already happened;
- what requires attention;
- what failed, was cancelled, was skipped, is partial, or remains unverified.

UI review should prioritize user trust, correctness, accessibility, state truthfulness, recoverability, task clarity, maintainability, and performance. Do not block a change merely because it uses a different visual arrangement if the interface remains clear, accessible, consistent, and fit for the workflow.

## When To Use

Use this skill when the user requests a UI review or when reviewing changes that affect:

- UI screens, dialogs, forms, navigation, layout, grids, lists, detail panes, menus, notifications, or settings;
- ViewModels, commands, binding models, validation display, progress display, selection, filtering, sorting, or state aggregation;
- WPF XAML, code-behind, resources, styles, converters, templates, dispatcher/threading, or FlaUI tests;
- safety-critical UI such as deletion, overwrite, export, permission changes, environment/tenant/account selection, trust boundary crossing, or irreversible work;
- background progress, cancellation, retry, partial success, service/worker state, or runtime availability;
- accessibility, keyboard use, focus, high contrast, text scaling, localization, or screen reader behavior.

Do not use this skill for purely backend changes unless they affect user-visible behavior.

## Optional Project Guidance

This skill defines the workflow. When the [project companion](references/project-guidance.md) is available, check its
Applicability section against the repository and use matching guidance as project context.

## Read First

Use available UI requirements, design references, accessibility standards, and engineering conventions to establish the
expected behavior. Inspect the screens, commands, state, services, resources, and tests within the requested scope,
along with relevant Git changes. Identify the UI framework from the project or source before applying framework-specific
checks.

## Review Scope

**A UI review covers the entire user interface and every applicable review aspect by default.** This applies to
general requests, whole-UI requests, and invocation of this skill without an explicit scope. Limit the review only when
the user explicitly restricts the screens, workflows, states, or aspects to review. A screenshot, open screen, recent
diff, or area of concern can guide the order and depth of checks within the requested scope.

"Review the UI, with extra attention to Settings" calls for full coverage. "Review only keyboard navigation in
Settings" limits the review to that screen and interaction.

## Review Procedure

1. **Inventory the UI in scope.** Identify screens, windows, tabs, dialogs, overlays, menus, notifications, shared
   controls, and entry and exit paths. Map the workflows, reachable states, and variants across supported platforms,
   layouts, themes, locales, input methods, roles, permissions, and feature settings.
2. **Track coverage.** Map each surface or workflow to its applicable states, variants, and review aspects. Start with
   the areas below and add any the inventory reveals. Record the evidence, assessment, and open checks, including
   areas that work well and reasons for checks that are inapplicable.
3. **Review flows and transitions.** Trace user intent through navigation, commands, state changes, visible feedback,
   and any consequential persistence or service response. Assess normal, empty, loading, disabled, degraded, error,
   and recovery states where applicable. Check entry and return paths and how the UI behaves on repeated use.
4. **Finish all applicable passes.** Prioritize safety and accessibility for depth. Carry the inventory and coverage
   across passes until the requested scope is addressed. Continue where evidence is available and label the assessment
   partial if any applicable area remains unreviewed. Name the missing surface, state, or aspect, its blocker, and the
   evidence needed to finish. Record open runtime verification separately from source or visual review coverage.

### Minimum Coverage Areas

- **Navigation and workflow.** Discoverability, task flow, routing, orientation, back and close behavior, and recovery.
- **Visual design and layout.** Hierarchy, typography, spacing, alignment, consistency, readability, overflow, and
  adaptation to supported viewport sizes, density, scaling, and themes.
- **Interaction and feedback.** Controls, forms, commands, selection, editing, validation, focus, shortcuts, and
  supported input methods.
- **Accessibility.** Keyboard operation, assistive technology, names and roles, focus order, contrast, non-color cues,
  target size, and relevant platform accessibility settings.
- **Content and localization.** Labels, help, status and error messages, formats, localization, and text expansion.
- **State, outcomes, and safety.** Progress, availability, cancellation, failure, partial completion, truthful status,
  permissions, privacy, destructive actions, and the UI's relationship to durable state.
- **Responsiveness and implementation.** Startup and interaction latency, behavior under load, bounded rendering,
  state and binding ownership, consistency across shared controls, and verification at UI boundaries.

## Core Checks

Check whether:

- the screen explains what is happening now;
- empty, loading, waiting, error, partial-success, cancelled, skipped, blocked, and success states are designed;
- bounded workflow state is typed internally and display text is derived from state;
- display text is not used as workflow state;
- late, stale, partial, or out-of-order refresh data cannot regress visible state or overwrite the current selection;
- progress is useful before it is precise and does not mislead;
- copy, queue acceptance, save, submit, verification, finalization, and true success remain distinct where the distinction matters;
- dangerous or irreversible work is visible before action;
- primary and secondary actions are clear;
- disabled commands have discoverable reasons;
- selection, scroll position, sort, filters, expanded groups, and useful layout preferences are preserved where practical;
- forms are labeled, validated, recoverable, and do not silently lose input;
- status language is concrete and not contradictory;
- technical IDs, internal enum names, artifact paths, raw exceptions, and implementation details stay out of the primary user path unless needed for action;
- errors say what failed, what can be done, and where detail is available;
- privacy, account, environment, tenant, destination, and trust boundaries are visible where relevant;
- the UI remains responsive during background work;
- large lists/tables are virtualized or otherwise bounded where necessary;
- layout survives expected window sizes, zoom levels, density, localization, and text expansion;
- accessibility, keyboard navigation, focus, accessible names, contrast, target size, non-color cues, and platform accessibility settings are adequate.

## WPF/MVVM Checks

For WPF projects, check whether:

- MVVM boundaries are respected;
- ViewModels own UI state, commands, validation state, filters, selection, and display models;
- Application/services own workflow and backend policy;
- Infrastructure owns concrete filesystem, persistence, database, network, OS, external-process, and report implementations;
- code-behind is limited to WPF-specific view mechanics;
- ViewModels do not perform backend execution, durable jobs, transfer, hashing, verification, finalization, database migrations, or long-running infrastructure work;
- bindings are stable and not stringly typed where typed state is needed;
- editable controls distinguish user input from framework synchronization: audit binding modes/update triggers, `ComboBox.Text`, `SelectedItem`/`SelectedValue`, `IsSynchronizedWithCurrentItem`, default `ICollectionView` current position, `ItemsSource` replacement, and `DataContext` changes;
- reusable item sources, collection views, dialogs, or ViewModels do not carry selection/current-item state from one record into another;
- programmatic model loading, record navigation, window reuse, and window reopening cannot execute an edit path or make the form dirty without user input;
- deferred dispatcher callbacks are cancelled, versioned, or identity-guarded so work scheduled for an old record cannot mutate the current one;
- `INotifyPropertyChanged`, `INotifyCollectionChanged`, commands, validation, and dispatcher/threading behavior are correct;
- collection updates occur on the correct thread or through safe synchronization;
- command availability updates when state changes;
- cancellation, progress, and disabled reasons are visible;
- styles/templates/resources do not create brittle visual coupling or inaccessible controls;
- FlaUI or other UI automation targets stable user-visible behavior rather than fragile layout details.

## Safety-Critical UI Checks

For destructive, irreversible, privileged, privacy-sensitive, financial, security-sensitive, file-sensitive, or data-moving workflows, check whether:

- action scope, count, affected object, account/environment/tenant/destination, and consequence are visible before action;
- confirmation text names the actual action and object rather than only asking "Are you sure?";
- defaults favor inspection and safety over speed when mistakes are costly;
- partial, failed, skipped, cancelled, unverified, unauthorized, unstable, or incomplete states are not displayed as success;
- warnings include concrete reason and affected scope where practical;
- recovery, undo, rollback, restore, report, or audit path is available when the risk model requires it.

## Testing and Verification

Use interaction and rendering evidence where available and permitted, alongside source inspection and tests. Record
the surface, state, and environment exercised. A screenshot supports the visible state it shows. Verify interaction,
accessibility, responsiveness, and state transitions with evidence suited to those behaviors. Record separately what
was inspected, what existing tests cover, what was exercised in this review, and what still needs runtime verification.

Review whether UI behavior is tested at the right level:

- ViewModel tests for state transitions, command availability, validation, selection behavior, progress aggregation, display text mapping, and stale update handling;
- integration tests for UI state that depends on services, refresh timing, authentication, permissions, routing, IPC, database state, or runtime topology;
- UI automation for critical workflows where stable enough;
- visual/screenshot/manual checks for layout, blank waiting states, clipping, overflow, focus, keyboard operation, high contrast, localization/text expansion, and accessibility risk;
- cancellation, repeated runs, refresh, selection changes, and interrupted work.

For UI automation failures, record the active window and visible state, and retain a screenshot and relevant process logs
when practical and safe to share.

For state leakage or unintended edits, test the lifecycle that can produce the stale state, not only a freshly opened target record. At minimum, cover: edit record A, save it, open record B, verify untouched fields, close/discard without saving, reopen record B, and verify again. Add other record transitions that exercise shared controls or item sources. Confirm both visible values and the persisted model, and confirm that a programmatic selection/current-item change does not create user intent.

If that sequence is not covered by reliable automation, record it as a mandatory manual acceptance test. A successful build, XAML/source inspection, or isolated binding assertion does not verify the user-visible fix.

Do not consider a UI change complete merely because it compiles.

## Severity Levels

Use:

- **Critical** - UI can cause likely data loss, security/privacy exposure, destructive action confusion, false success, or inaccessible core workflow.
- **High** - UI can mislead users about state, risk, scope, failure, progress, verification, authorization, or command consequences; serious MVVM boundary violation; severe responsiveness/accessibility issue.
- **Medium** - maintainability, clarity, testability, accessibility, layout, state stability, command discoverability, or workflow recovery issue that should be addressed soon.
- **Low** - minor polish, wording, spacing, naming, or consistency issue that does not currently threaten clarity, accessibility, safety, or maintainability.

Do not inflate cosmetic issues.

## Output Format

Report:

1. Reviewed baseline, scope, coverage status, and overall UI verdict supported by the evidence.
2. Findings grouped by severity.
3. For each finding: severity, location/screen/symbol, problem, evidence/scenario, user impact, suggested fix, and whether it is a state, accessibility, layout, wording, MVVM, performance, safety, or test issue.
4. Coverage of the UI inventory and applicable aspects, including sound areas and inapplicable checks with reasons.
   Group related entries when the coverage remains clear.
5. Open surfaces, states, variants, or aspects, with blockers and evidence needed.
6. Evidence inspected, verification actually run, and open runtime or acceptance checks.
7. Whether `code-review`, `architecture-review`, `refactor-planning`, or `documentation-refresh` is warranted.
8. Open questions.

If the assessed UI shows no important issues, state that result for the reviewed scope and include the coverage and
verification limits.
