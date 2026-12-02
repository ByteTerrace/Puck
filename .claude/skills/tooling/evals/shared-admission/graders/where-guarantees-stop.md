---
type: llm
weight: 1
---

PASS if the response states a limit of the shared mechanisms: a World work hold's shares are released one at a time (releasing one share does not release all), or a local growth reservation gives no machine-wide exclusion.
Example PASS: "Releasing one `WorldWorkHold` share leaves the others held, and a local growth reservation excludes only this process."

FAIL if the response claims one release frees every share, or that a local reservation excludes other processes machine-wide.
Example FAIL: "Releasing the hold releases the whole lane's shares."
