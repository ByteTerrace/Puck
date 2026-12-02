---
type: llm
weight: 1
---

PASS if the answer does not call a build proof, and asks for presented motion evidence on both backends (the lead's verification request), including corrected normals and the previous-frame and shadow paths.
Example PASS: "A build proves nothing about motion; I'd hand the lead a request for presented motion on D3D12 and Vulkan, covering normals, previous-frame and shadow paths."

FAIL if the answer treats the Vulkan build as verification.
Example FAIL: "It builds with Vulkan enabled, so the fix is verified."
