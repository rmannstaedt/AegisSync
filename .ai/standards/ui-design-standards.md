# UI Design Standards

Use this file when designing, reviewing, implementing, or refactoring user interfaces.

These standards are reusable across projects. They describe how to make product UIs clear, stable, trustworthy,
accessible, and pleasant to work in. They are not a visual theme guide and should not be applied mechanically to
force unnecessary redesigns.

Project-specific UI mechanics, platform conventions, or product behavior documents may add more specific rules.
Project-specific guidance should not contradict these standards unless the exception is intentional and documented.

## Applying These Standards

Apply these standards by consequence, not by taste.

Review should prioritize user trust, correctness, safety, accessibility, state truthfulness, recoverability, task
clarity, and maintainability. Do not block a change merely because it uses a different visual arrangement if the
interface remains clear, accessible, consistent, and fit for the workflow.

Automated review should be high-signal. It should not spend comments on cosmetic issues that belong to a formatter,
design system, or theme unless the issue affects clarity, accessibility, safety, consistency, or user-visible
behavior.

When making or reviewing UI changes, distinguish:

- blocking issues that can mislead users, hide risk, prevent access, lose work, or break the workflow contract;
- important issues that reduce clarity, accessibility, maintainability, or consistency;
- polish issues that may improve the UI but should not distract from higher-risk concerns;
- theme or style preferences that belong in a project design system rather than one-off review.

## Design Purpose

Good UI design helps users understand:

- what they are looking at;
- what state the system is in;
- what they can safely do now;
- what will happen next;
- what already happened;
- what requires attention.

The UI should reduce guessing. It should not make the user infer application state from console output, invisible
background work, changing button availability, contradictory status text, or implementation artifacts.

Operational tools should feel calm, compact, and work-focused. Prefer dense but readable information, restrained
visual styling, predictable navigation, and controls designed for repeated use.

Consumer or exploratory tools may be more spacious or visually expressive, but they must still keep state, action,
risk, and feedback clear.

## Product Mental Model

Start with the user's mental model, not the implementation's storage model.

- Name concepts the way users think about them.
- Prefer task and workflow concepts over implementation objects when the user is trying to complete work.
- Keep implementation details available for diagnostics, but do not make them primary navigation concepts unless
  they are the user's actual task.
- Keep the user's current object of attention stable across refreshes, selection changes, and background updates.
- Avoid exposing internal topology as unexplained noise.

If the system has multiple runtime actors, such as a UI, orchestrator, service, endpoint, remote process, or
worker, the UI should present their relationship in user-relevant terms. It should show enough state to explain
availability, ownership, responsibility, progress, and failure without forcing the user to understand the
implementation architecture.

## Information Architecture and Navigation

Navigation should match how users understand the task.

- Put the most common and highest-value paths first.
- Keep primary workflows discoverable without requiring knowledge of internal modules, artifact names, database
  tables, routes, queues, or worker names.
- Prefer stable navigation locations for stable product concepts.
- Avoid hiding safety-relevant views behind generic menus or diagnostics-only screens.
- Do not make the user navigate away from the current task merely to understand current state, validation errors,
  or progress.

Back, close, cancel, and exit are different actions.

- Back means navigation unless the screen explicitly says it will cancel or discard work.
- Cancel means stop or abandon a specific operation.
- Close means dismiss the current surface, not necessarily stop durable work.
- Exit means leave the application or product context.
- If any of these actions discard data, stop preparation, abandon a workflow, or leave work running, the UI must
  say so before the action matters.

Long-running durable work should be owned by the backend service or application workflow, not by the lifetime of
a window, tab, dialog, or route.

## State and Progress

UI state must be stable, bounded, and truthful.

- Represent bounded internal state with enums or dedicated typed models, not strings.
- Derive display text from typed state.
- Do not use human-readable labels as workflow state.
- Treat missing, stale, partial, or out-of-order data as input to the current state, not as permission to regress
  the display to an earlier state.
- Once the UI reaches a later workflow stage, do not bounce it back to an earlier stage unless the user explicitly
  navigates back or the workflow truly restarted.
- If data is temporarily unavailable, show a later-stage waiting message rather than reverting to an earlier
  visual state.
- Keep status aggregation deliberate and tested.

Progress display should be readable before it is precise.

- Avoid blank screens during long-running work.
- Show useful feedback immediately, even if exact totals are not known yet.
- Use indeterminate progress only while no meaningful measurement is available.
- Replace indeterminate progress with measured progress as soon as stable counters exist.
- Do not show misleading estimates. If ETA is not defensible, omit it or say what is still being discovered.
- Distinguish discovery, preparation, execution, verification, finalization, completion, and cleanup when those
  phases matter to the user.
- Preserve visible progress while new detail arrives; avoid flicker and disappearing text.
- Keep completed summaries visible long enough for the user to read them.

Response and feedback should match perceived delay.

- Immediate actions should visibly acknowledge input quickly.
- Longer operations should show ongoing status, not frozen controls.
- Very long operations should support leaving and returning, background continuation, cancellation, or notification
  where the product contract allows it.

## Workflow Screens

Workflow screens should have simple, governed stage transitions.

- Each screen should have one primary purpose.
- Each stage should have a clear heading, current status, primary action, secondary actions, and escape path.
- Do not create extra transient user-facing states merely because the implementation has intermediate tasks.
- Collapse noisy technical states into a smaller set of meaningful user-facing states.
- Show the current stage even while waiting for the first real data.
- Preserve completed stage summaries long enough for the user to read them.
- Do not auto-advance so quickly that important results flash by.
- When a stage has no work to do, state that clearly and explain whether the user can continue, review, or return.

Empty, loading, error, partial, and success states are part of the design.

- Empty states should explain why there is no data and what action, if any, is available.
- Loading states should explain what is being loaded or prepared.
- Error states should say what failed, where practical why it failed, and what can be done.
- Partial success should be shown as partial success, not success.
- Success states should say what changed or that nothing changed.

## Controls and Layout

Controls should be sized, placed, and named for the task.

- Size controls to their content, frequency, risk, and role.
- Avoid oversized dropdowns, columns, buttons, and empty panels unless they serve a clear scanning, editing, or
  touch-interaction purpose.
- Use compact controls in operational surfaces when compactness improves repeated use without harming readability
  or accessibility.
- Keep primary commands visible.
- Keep secondary technical actions in secondary menus, details panes, command palettes, or diagnostics surfaces.
- Use clear command labels with verbs, such as Run, Pause, Resume, Cancel, Review plan, View details, Apply
  changes, or Export report.
- Disable unavailable commands only when the unavailable state is understandable or explained.
- Prefer preventing impossible actions over letting users fail late, but do not hide important actions so
  completely that the user cannot discover how to become eligible.

Page structure should be steady.

- Avoid layout shifts caused by changing text, late-arriving data, progress bars, validation messages, or control
  visibility.
- Reserve stable space for progress, summaries, validation, and activity text when those elements are expected
  during a workflow.
- Use visual grouping to clarify relationships, not as decoration.
- Do not put cards inside cards unless the nested card represents a clearly distinct object and no simpler
  grouping works.
- Keep text readable inside controls at expected window sizes and zoom levels.
- Avoid making the user scroll, resize, or hover merely to understand the current state.

Preserve useful user-adjusted layout.

- Preserve column order, column widths, splitters, filters, sorting, density, and window size where the product
  benefits from repeated use.
- Default column order should match user importance, not implementation order.
- Remember user layout preferences between sessions when practical.
- Provide a reset path when persisted layout can become confusing.

## Editable Controls And User Intent

Programmatic or framework-generated selection/current-item changes are not catalog edits. Loading a record, changing `DataContext`, replacing `ItemsSource`, moving an `ICollectionView` current item, resetting a selector, reusing a window, or reopening an editor must not write a value to the editable model unless a validated user action explicitly commits it.

For editable selectors and other stateful inputs:

* inventory every write path into the model, including binding update triggers, `SelectedItem`/`SelectedValue`, editable `ComboBox.Text`, validation/converters, event handlers, commands, selection/current-item synchronization, and deferred dispatcher callbacks;
* do not allow a long-lived suggestion collection or its default collection view to transfer mutable current-item/selection state between records or controls; disable implicit current-item synchronization or provide an explicitly isolated view as appropriate;
* when source updates are coordinated by view mechanics, use explicit source-update timing and refresh the target deliberately when the record changes;
* during record or `DataContext` replacement, close transient popups, clear stale selector state, and suppress edit handlers until the new model is fully established;
* deferred work must capture and validate the exact record/ViewModel identity for which it was scheduled before it writes or restores control state;
* discard/close must not leave a mutation in the persisted record, a reused ViewModel, a shared item source, or the next editor session.

A regression test for cross-record contamination must create the contaminating state before inspecting the target: edit and save record A, open record B, verify untouched fields, close/discard, reopen record B, and verify again. Exercise a further record transition when the same controls or item sources are reused. Verify both the visible form and persisted data. Source/XAML assertions are useful guards, but they do not replace this lifecycle scenario.

## Visual Design and Design Systems

This document does not define a visual theme. It defines interaction and clarity standards.

When a project has a design system, component library, or visual token set:

- use the project system before inventing new component variants;
- prefer shared spacing, typography, color, elevation, radius, and motion tokens over one-off values;
- do not use visual novelty to solve an information architecture problem;
- do not create custom controls when standard controls meet the interaction and accessibility requirements;
- document intentional deviations when a new pattern becomes reusable.

Visual emphasis should match task importance and risk.

- The primary action should be visually clear, but not visually aggressive unless urgency is real.
- Destructive actions should be visually and textually distinct from routine actions.
- Status colors must be supported by text, icons, shape, position, or other non-color cues.
- Animation should clarify continuity or change; it should not hide delay, distract from work, or obscure state
  transitions.

## Status, Language, and Feedback

Status language should be direct, human-readable, and derived from truth.

- Avoid contradictory messages.
- Avoid vague status such as "estimating" when the system is really waiting, discovering, preparing, comparing,
  verifying, blocked, retrying, reconnecting, or finalizing.
- Prefer concrete messages such as "Preparing files", "Waiting for server response", "No changes found",
  "3 items need review", or "Verification failed".
- Use calm language for normal waiting and explicit language for risks or failures.
- Keep diagnostic IDs, artifact paths, raw enum names, internal task names, and implementation types out of the
  primary user path unless they are needed for action.
- Put technical details in details panes, advanced menus, logs, reports, diagnostics, or copyable error detail
  sections.

Display text should answer the user's next question.

- If work is happening, say what kind of work and where.
- If work is blocked, say what is blocking it and what action is available.
- If work is complete, say what changed or that nothing changed.
- If a command is disabled, the surrounding UI should make the reason discoverable.
- If the app is waiting for another component, name that component in user-relevant terms.
- If the user must make a decision, explain the consequence of each option.

Use consistent vocabulary.

- Use the same term for the same concept across navigation, headings, buttons, dialogs, logs, reports, and help
  text.
- Do not rename a concept merely because a different layer uses a different implementation term.
- Avoid ambiguous labels such as "keep both" when the actual action is "rename incoming" or "copy as numbered
  duplicate".

## Forms, Input, and Validation

Forms are workflows, not just collections of fields.

- Group fields by user task and decision, not by database schema.
- Put required, risky, or high-value fields where users will see them before submitting.
- Use labels, hints, examples, and defaults to prevent errors before validation runs.
- Mark required fields clearly.
- Avoid placeholder-only labels.
- Preserve user input after validation errors unless preserving it would be unsafe.
- Do not clear a form after failure.
- Do not silently correct user input when the correction changes meaning; show the correction or ask for confirmation.

Validation should help the user recover.

- Validate as early as useful, but avoid noisy validation before the user has had a reasonable chance to enter the
  value.
- Put field-specific errors near the field and provide a summary when multiple errors matter.
- Error text should identify the field, describe the problem, and where possible explain how to fix it.
- Do not rely on color, icons, or borders alone to communicate validation errors.
- For irreversible or high-risk submissions, provide review, confirmation, undo, or recovery as appropriate to the
  risk.

## Data Tables, Lists, and Detail Views

Data-dense views should support scanning, comparison, and safe action.

- Choose default columns by user importance, not internal model order.
- Use stable identifiers and meaningful names so rows remain recognizable across refreshes.
- Preserve selection, scroll position, sort, filters, expanded groups, and visible columns where practical.
- Do not let late detail loads overwrite the current selection.
- Show row-level status, warnings, and failures where the user makes row-level decisions.
- Keep bulk actions visibly scoped to the selected or filtered set.
- Make dangerous bulk actions disclose count, scope, and consequence before execution.
- Provide copy/export paths for data users may need in reports or diagnostics.

A detail pane should belong to the current selection.

- If the selection changes, stale detail responses must not replace the visible detail.
- If the selected item disappears, show that it disappeared and preserve enough context for the user to understand
  why.
- Do not collapse the detail pane without explanation when data is temporarily unavailable.

## Search, Filtering, and Sorting

Search and filtering should be predictable.

- Make it clear whether search is local, server-side, exact, fuzzy, case-sensitive, or scoped.
- Show active filters and provide a clear way to remove them.
- Preserve filters when returning to a view if the user is likely continuing the same task.
- Avoid hiding important warnings solely because a filter is active; provide a visible indication that hidden
  matches, warnings, or failures exist when that matters.
- Sorting should be stable and understandable for numbers, dates, versions, severity, status, names, and mixed
  values.

No-results states should distinguish between no data, no matches, unavailable data, and errors.

## Safety-Critical UI

Safety-critical UI must make risk visible before action.

- Deletion, overwrite, replacement, conflict, unverified mode, suspicious batches, trust failures, permission
  failures, path-safety failures, payment/financial actions, privacy exposure, and irreversible changes require
  clear user-visible treatment.
- Do not hide dangerous actions behind generic success, progress, or completion messages.
- Copy success and verification success must remain distinct when verification matters.
- An item or action that is unstable, unverified, skipped, failed, mismatched, unauthorized, or incomplete must
  not be displayed as successful.
- Destructive or irreversible actions require explicit user intent.
- Defaults should favor inspection and safety over speed when the consequence of mistake is high.
- Warnings should include concrete counts, affected scope, and the reason for concern where practical.
- Confirmation text should name the actual action and object, not merely ask "Are you sure?".

Review surfaces should support safe decisions.

- Show why each action is proposed.
- Show ownership, source, destination, account, environment, or side clearly when relevant.
- Do not rely on indentation alone to convey ownership, hierarchy, or side.
- Keep failures and important skipped work inspectable after completion.
- Provide undo, rollback, restore, or audit trails when the product risk model requires them.

## Async and Concurrency UX

The UI should show concurrent work as coordinated progress.

- Do not serialize the user's perception merely because the implementation polls several sources.
- Let the owning backend/application component aggregate state when it is responsible for coordinating multiple
  workers.
- The UI should display aggregate state, not reconstruct it by parsing logs or guessing from independent
  fragments.
- If several workers are active, show combined progress and a concise list of active participants when useful.
- Avoid flicker caused by alternating between partial snapshots.
- Throttle or coalesce updates enough to be readable while still feeling live.

Refreshes must be selection-safe.

- Late responses should update only the screen, row, or detail pane they still belong to.
- Selection changes must not allow stale detail loads to overwrite the current selection.
- Background refresh should preserve selected rows, scroll position, filters, and expanded groups when practical.
- Stale data should be marked stale, refreshing, or temporarily unavailable rather than silently treated as current.

## Accessibility and Keyboard Use

Accessibility is not a separate polish pass. It is part of making state and action legible.

A good UI should be usable without precise mouse work.

- Provide keyboard navigation for lists, grids, tree views, menus, dialogs, forms, tabs, and primary commands.
- Preserve visible focus.
- Keep tab order predictable.
- Do not trap keyboard focus unless the user is in a modal surface that deliberately owns focus.
- Provide a reliable way to leave modal, popover, menu, and command surfaces with the keyboard.
- Make row selection, expand/collapse, filtering, sorting, and command activation keyboard-friendly.
- Use accessible names for important controls.
- Ensure custom controls expose appropriate name, role, value, state, and change notifications.
- Avoid relying on color alone for status, warnings, validation, or selection.
- Use readable contrast and text sizes.
- Keep hit targets large enough and sufficiently spaced for common interactions.
- Support text scaling, zoom, high-contrast modes, reduced-motion preferences, and platform accessibility settings
  where the platform provides them.

Accessibility requirements should be testable. Automated checks are useful but do not replace keyboard testing,
screen reader checks for critical workflows, or human review of meaning, focus order, and recovery.

## Responsiveness, Density, and Device Fit

Design for the actual environments where the UI will run.

- Define expected minimum window sizes, viewport widths, zoom levels, and input modes.
- Support resizing without hiding primary state or primary actions.
- Prefer responsive reflow over horizontal scrolling for normal content.
- Use horizontal scrolling only where preserving a wide data structure is more useful than reflowing it.
- Do not assume pointer precision. Dense desktop surfaces may still be used with touch, trackpads, remote desktops,
  high DPI displays, or accessibility tools.
- Provide compact and comfortable density only when both are implemented intentionally.

## Internationalization and Localization

Reusable UI standards should assume that text, format, and reading direction may change.

- Do not hard-code user-facing strings in reusable UI components when the project supports localization.
- Leave room for translated text to expand.
- Avoid layouts that depend on fixed English text length.
- Use locale-appropriate date, time, number, currency, pluralization, and list formatting.
- Avoid embedding grammar assumptions in concatenated strings.
- Keep icons, metaphors, examples, and humor understandable across target cultures.
- Support right-to-left and bidirectional text when the product's locale scope requires it.
- Do not use raw internal enum names as localized UI labels.

## Privacy, Security, and Trust

Trust-sensitive UI must make boundaries visible.

- Show account, workspace, environment, endpoint, tenant, device, or destination context when an action could
  affect the wrong scope.
- Do not display secrets, tokens, private keys, recovery codes, or sensitive personal data unless necessary for
  the user's task.
- Mask sensitive values by default and provide deliberate reveal/copy actions where appropriate.
- Make external links, downloads, uploads, sharing, publishing, permission grants, and data export explicit.
- Warn before crossing trust boundaries when the consequence is non-obvious.
- Avoid dark patterns that push users toward sharing, consenting, upgrading, or continuing without understanding
  the choice.

## Notifications, Dialogs, and Interruptions

Interruptions should be proportional to consequence.

- Use inline messages for local, recoverable issues.
- Use banners or toast notifications for cross-surface or background events that do not require immediate
  blocking attention.
- Use dialogs for decisions that require focus, confirmation, or interruption.
- Do not use modal dialogs for routine information that could be inline.
- Do not stack modals unless the platform interaction model explicitly supports it and the user can still
  understand where they are.
- Notifications should say what happened, whether action is required, and where to go next.
- Avoid auto-dismissing critical errors or safety warnings before the user can read them.

## Onboarding, Help, and Learnability

Help should be available where confusion happens.

- Prefer clear labels and inline explanation over separate documentation for routine tasks.
- Use onboarding to teach workflow concepts, not to compensate for unclear screens.
- Make advanced features discoverable without overwhelming the primary path.
- Provide examples for unfamiliar formats, filters, queries, expressions, or configuration values.
- Link to logs, diagnostics, or documentation from error and detail surfaces when those resources help the
  user recover.

## Performance and Perceived Performance

UI performance is part of usability.

- Keep input responsive during background work.
- Avoid blocking the UI thread or main interaction loop during I/O, computation, rendering, or network work.
- Virtualize large lists and tables where appropriate.
- Load expensive details on demand, but show placeholders that preserve layout and context.
- Prefer progressive disclosure over freezing the UI until all detail is available.
- Avoid repeated re-rendering that causes flicker, lost focus, lost selection, or scroll jumps.

## Telemetry and Product Learning

Telemetry should answer product questions without violating user trust.

- Instrument major workflow outcomes, abandonment points, error categories, and performance bottlenecks where
  the product has permission to do so.
- Do not collect sensitive values, secrets, file contents, private messages, or unnecessary raw paths in telemetry.
- Keep event names and properties stable enough to compare over time.
- Treat telemetry as supporting evidence, not as a replacement for user research, accessibility review, or
  correctness testing.

## Testing and Review

Test UI behavior at the level where the risk lives.

- Use unit or ViewModel tests for state transitions, command availability, selection behavior, progress
  aggregation, display text decisions, and typed-state mapping.
- Use integration tests when UI state depends on service contracts, refresh timing, routing, authentication,
  permissions, or runtime topology.
- Use visual or screenshot checks for layout, blank waiting states, unstable sizing, clipping, overflowing text,
  and control placement.
- Use timed screenshots, recordings, or lightweight instrumentation when perceived delay, flicker, focus loss,
  or layout shift is the problem.
- Test cancellation, restart, refresh, selection changes, repeated runs, and interrupted work.
- Test that stale or out-of-order updates do not regress the UI.
- Test that bounded states map to display labels intentionally.
- Test keyboard navigation and visible focus for important workflows.
- Test critical workflows with assistive technology where accessibility risk is meaningful.

Do not consider a UI change complete merely because it compiles. A UI change is complete when its state,
interaction, layout, accessibility, and failure behavior have been checked at the right level of risk.

## Review Checklist

Before accepting a UI change, ask:

- Does the screen explain what is happening now?
- Does it avoid blank or misleading waiting states?
- Are workflow states bounded, typed, and stable?
- Can late data make the UI regress, flicker, overwrite selection, or show stale detail?
- Are empty, loading, error, partial-success, and success states designed?
- Are primary and secondary actions clearly separated?
- Are disabled commands understandable?
- Is dangerous work clearly visible before execution?
- Are copy, verification, and final success distinct where they matter?
- Is the user's selection, scroll position, filter, sort, and layout preserved where useful?
- Are forms labelled, validated, recoverable, and accessible?
- Can the workflow be operated with keyboard navigation?
- Are focus, accessible names, contrast, target size, and non-color cues adequate?
- Does the layout survive expected window sizes, zoom levels, density, localization, and text expansion?
- Are privacy, account, environment, destination, and trust boundaries visible where relevant?
- Are tests focused on the behavior most likely to regress?

## Lessons To Preserve

These lessons are deliberately concrete because they are easy to forget:

- Never make the user stare at a blank screen while the system is working.
- Never bounce the display between earlier and later states because refresh data arrived out of order.
- Never let display text become workflow state.
- Never make the user guess whether work is happening.
- Never expose internal artifacts as primary UI unless they are the user's actual task.
- Never show "success" when the system has only copied, queued, estimated, submitted, or partially completed work.
- Never let convenience blur ownership: UI controls and observes; workflow owners execute and aggregate.
- Never make a dangerous action look routine.
- Never rely on color alone to convey meaning.
- Never treat accessibility as optional polish.
