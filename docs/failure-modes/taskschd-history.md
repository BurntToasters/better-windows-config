# Task Scheduler history failure modes

History comes from the event log `Microsoft-Windows-TaskScheduler/Operational`. The reader is part of
`Bwc.TaskScheduler` and only reads. Turning the log on or off is a change and goes through the writer.

## A. Log state

- **A1. The log is off and the page looks empty.** The log is off by default. The reader reports the
  state of the log and the events separately. The view says that history is off, also when old events
  exist.
- **A2. The log cannot be read.** Access denied, a stopped Event Log service and a missing log are three
  different results, and none of them is an empty list.
- **A3. The user turns history on without administrator rights.** Windows refuses it. The code is passed
  on, and the state that is shown is read again and not assumed.
- **A4. The state of another computer is mixed with the local one.** The reader is bound to the same
  computer as the manager. Turning history on or off is refused for another computer.

## B. Events

- **B1. Events of another task are shown.** The query matches the full task path exactly. A path that
  only starts the same does not match.
- **B2. A task name breaks the query.** Names can hold quotes and other special characters. The query
  language has no escape for both kinds of quotes in one value. Such a name is matched in code and not in
  the query.
- **B3. A very large log blocks the page.** Events are read newest first and a page at a time. A read can
  be cancelled. The page never reads the whole log to count it.
- **B4. New events arrive between two pages.** The next page starts at the bookmark of the last event and
  not at a number, so no event is shown twice or left out.
- **B5. The message of an event is missing.** The event is shown with its number and its values.
- **B6. Times are shown in UTC.** The log stores UTC. The view shows local time.
- **B7. An event has fields that are not known.** Fields are read by name. A missing field is empty and
  not an error.
- **B8. Handles leak.** Each event and result set is a handle. All are closed, also after an error.

## C. Task Status on the start page

- **C1. The totals count events and not runs.** A run has several events with one instance id. A run is
  counted once.
- **C2. A run without an end is counted as failed.** It is running only if the running list holds it.
  Otherwise the end is unknown, for example after a power loss, and is not counted as success or failure.
- **C3. A run that began before the period.** The period selects runs by their start.
- **C4. A program that returns a number other than 0.** Classic counts by the events of the task and not
  by the exit code. The rule is taken from a live comparison and noted in the inventory (HOME-002).
- **C5. The log is off.** The page shows no totals at all.
- **C6. The oldest event is newer than the start of the period.** The log is limited in size. The page
  says from which time on it has data.
