"""Measure one CLI process, including startup, model loading and file I/O."""

import json
import os
import subprocess
import sys
from time import perf_counter

command = (
    [os.path.splitext(sys.argv[1])[0] + ".exe", *sys.argv[2:]]
    if os.name == "nt" else ["dotnet", *sys.argv[1:]]
)
start = perf_counter()
with subprocess.Popen(command, stdout=subprocess.DEVNULL) as child:
    if child.wait() != 0:
        raise SystemExit(child.returncode)
    elapsed = perf_counter() - start
    if os.name == "nt":
        import ctypes as ct

        class Counters(ct.Structure):
            _fields_ = [("size", ct.c_uint32), ("faults", ct.c_uint32),
                        ("peak_working_set", ct.c_size_t), ("other", ct.c_size_t * 7)]

        counters = Counters()
        counters.size = ct.sizeof(counters)
        if not ct.windll.psapi.GetProcessMemoryInfo(
                ct.c_void_p(int(child._handle)), ct.byref(counters), counters.size):
            raise ct.WinError()
        peak_bytes = counters.peak_working_set
    else:
        import resource
        peak_bytes = resource.getrusage(resource.RUSAGE_CHILDREN).ru_maxrss
        if sys.platform != "darwin":
            peak_bytes *= 1024

print(json.dumps({"ms": round(1000 * elapsed), "peakMiB": round(peak_bytes / 1024**2, 1)}))
