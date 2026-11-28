"""Prototype: capture primary monitor via GDI and stream raw RGB over TCP.

NOT a real extended monitor. Prototype only. Requires no third-party deps.
"""
import socket, struct, ctypes
from ctypes import wintypes

user32 = ctypes.windll.user32
gdi32 = ctypes.windll.gdi32

def capture_screen():
    hdc = user32.GetDC(0)
    w = user32.GetSystemMetrics(0)
    h = user32.GetSystemMetrics(1)
    memdc = gdi32.CreateCompatibleDC(hdc)
    bmp = gdi32.CreateCompatibleBitmap(hdc, w, h)
    gdi32.SelectObject(memdc, bmp)
    gdi32.BitBlt(memdc, 0, 0, w, h, hdc, 0, 0, 0x00CC0020)
    # extract pixels
    bmi = ctypes.create_string_buffer(40)
    struct.pack_into('<IiiHHIIiiIIII', bmi, 0, 40, w, -h, 1, 24, 0, 0, 0, 0, 0, 0, 0, 0)
    buf = ctypes.create_string_buffer(w * h * 3)
    gdi32.GetDIBits(memdc, bmp, 0, h, buf, bmi, 0)
    gdi32.DeleteObject(bmp); gdi32.DeleteDC(memdc); user32.ReleaseDC(0, hdc)
    return w, h, buf.raw

def main():
    srv = socket.socket(); srv.bind(("0.0.0.0", 9000)); srv.listen(1)
    print("listening 9000"); conn, _ = srv.accept()
    while True:
        w, h, data = capture_screen()
        conn.sendall(struct.pack("<II", w, h) + data)

if __name__ == "__main__":
    main()
