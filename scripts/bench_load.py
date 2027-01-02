"""Нагрузка процесса Windows и всей первой видеокарты NVIDIA за один прогон."""

import atexit
import ctypes as c
from functools import cache
from statistics import fmean
from threading import Event, Thread
from time import perf_counter


_kernel = c.WinDLL("kernel32.dll", use_last_error=True)
_kernel.OpenProcess.restype = c.c_void_p
_cpu_count = _kernel.GetActiveProcessorCount(0xFFFF)  # Все группы процессоров.
_MIB = 1024 ** 2


class _MemoryCounters(c.Structure):
    _fields_ = [
        ("cb", c.c_uint32), ("PageFaultCount", c.c_uint32),
        ("PeakWorkingSetSize", c.c_size_t), ("WorkingSetSize", c.c_size_t),
        ("quotas_and_pagefile", c.c_size_t * 6),
    ]


def _cpu_seconds(handle):
    # FILETIME хранит интервалы по 100 нс. Складываем время ядра и пользователя.
    created, exited, kernel, user = (c.c_uint64() for _ in range(4))
    if not _kernel.GetProcessTimes(handle, c.byref(created), c.byref(exited),
                                   c.byref(kernel), c.byref(user)):
        raise c.WinError(c.get_last_error())
    return (kernel.value + user.value) / 10_000_000


def _ram_peak(handle):
    # Windows хранит пик рабочего набора за всю жизнь процесса, включая загрузку модели.
    counters = _MemoryCounters()
    counters.cb = c.sizeof(counters)
    if not _kernel.K32GetProcessMemoryInfo(handle, c.byref(counters), counters.cb):
        raise c.WinError(c.get_last_error())
    return counters.PeakWorkingSetSize / _MIB


def _check(function, *args):
    status = function(*args)
    if status:
        raise RuntimeError(f"{function.__name__}: NVML {status}")


@cache
def _device():
    nvml = c.WinDLL("nvml.dll")
    _check(nvml.nvmlInit_v2)
    atexit.register(nvml.nvmlShutdown)
    handle = c.c_void_p()
    _check(nvml.nvmlDeviceGetHandleByIndex_v2, 0, c.byref(handle))
    return nvml, handle


def gpu() -> dict:
    """Снимок GPU 0 со всеми фоновыми приложениями, без вычитания простоя."""
    nvml, device = _device()
    utilization = (c.c_uint * 2)()  # Ядро, память.
    memory = (c.c_uint64 * 3)()  # Всего, свободно, занято (в байтах).
    power, temp = c.c_uint(), c.c_uint()
    _check(nvml.nvmlDeviceGetUtilizationRates, device, utilization)
    _check(nvml.nvmlDeviceGetMemoryInfo, device, memory)
    _check(nvml.nvmlDeviceGetPowerUsage, device, c.byref(power))
    _check(nvml.nvmlDeviceGetTemperature, device, 0, c.byref(temp))
    return dict(gpu_pct=utilization[0], vram_mib=memory[2] / _MIB,
                power_w=power.value / 1000, temp_c=temp.value)


class Load:
    """Вызывать stop() до завершения измеряемого процесса."""

    def __init__(self, pid: int):
        self.pid = pid
        self._handle = None

    def start(self):
        if self._handle is not None:
            raise RuntimeError("Замер уже идёт")
        self._samples = [gpu()]
        self._event = Event()
        self._error = None
        self._thread = Thread(target=self._poll, daemon=True)
        raw = _kernel.OpenProcess(0x1000, False, self.pid)  # PROCESS_QUERY_LIMITED_INFORMATION
        if not raw:
            raise c.WinError(c.get_last_error())
        self._handle = c.c_void_p(raw)
        try:
            self._cpu = _cpu_seconds(self._handle)
            self._start = perf_counter()
            self._thread.start()
        except BaseException:
            self._close()
            raise
        return self

    def _poll(self):
        try:
            while not self._event.wait(0.175):
                self._samples.append(gpu())
        except Exception as exc:
            self._error = exc

    def _close(self):
        _kernel.CloseHandle(self._handle)
        self._handle = None

    def stop(self) -> dict:
        if self._handle is None:
            raise RuntimeError("Замер не запущен")
        self._event.set()
        try:
            elapsed = perf_counter() - self._start
            cpu = _cpu_seconds(self._handle) - self._cpu
            ram = _ram_peak(self._handle)
        finally:
            self._close()
            self._thread.join()
        if self._error:
            raise self._error

        self._samples.append(gpu())
        load = [s["gpu_pct"] for s in self._samples]
        power = [s["power_w"] for s in self._samples]
        return dict(
            cpu_pct=100 * cpu / (elapsed * _cpu_count), ram_peak_mib=ram,
            gpu_mean_pct=fmean(load), gpu_peak_pct=max(load),
            vram_peak_mib=max(s["vram_mib"] for s in self._samples),
            power_mean_w=fmean(power), power_peak_w=max(power),
            temp_peak_c=max(s["temp_c"] for s in self._samples), samples=len(load),
        )
