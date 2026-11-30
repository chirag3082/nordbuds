"""Raw RFCOMM probe: python probe.py <bt-address> <cmd>[:<payload>] ... (hex). Connects by service GUID. Sends whatever you type: keep to 01xx reads.
import ctypes, struct, sys, time, uuid
from ctypes import wintypes as w
ws = ctypes.WinDLL('ws2_32', use_last_error=True)
ws.socket.restype = ctypes.c_size_t
for f in ('connect','send','recv','closesocket','setsockopt'):
    getattr(ws, f).argtypes = None
SPP = uuid.UUID('0000079A-D102-11E1-9B23-00025B00A5A5')

class Link:
    def __init__(self, addr, svc=SPP):
        wsa = ctypes.create_string_buffer(512); ws.WSAStartup(0x202, wsa)
        self.s = ctypes.c_size_t(ws.socket(32, 1, 3))
        sa = struct.pack('<HQ', 32, addr) + svc.bytes_le + struct.pack('<I', 0)  # SOCKADDR_BTH is pack(1), 30 bytes
        if ws.connect(self.s, sa, len(sa)) != 0:
            raise OSError('connect failed WSA %d' % ws.WSAGetLastError())
        t = ctypes.c_int(400)
        ws.setsockopt(self.s, 0xFFFF, 0x1006, ctypes.byref(t), 4)
        self.seq = 0x10; self.buf = b''
    def send(self, cmd, payload=b''):
        self.seq = (self.seq + 1) & 0x7F
        body = struct.pack('<HHBH', 0, cmd, self.seq, len(payload)) + payload
        f = bytes([0xAA, len(body)]) + body
        print('TX', f.hex(' ')); ws.send(self.s, f, len(f), 0)
    def pump(self, secs):
        out, end = [], time.time() + secs
        while time.time() < end:
            b = ctypes.create_string_buffer(2048)
            n = ws.recv(self.s, b, 2048, 0)
            if n == 0: print('CLOSED'); break
            if n > 0:
                print('RX', b.raw[:n].hex(' ')); self.buf += b.raw[:n]
        return out
    def close(self): ws.closesocket(self.s)

if __name__ == '__main__':
    l = Link(int(sys.argv.pop(1).replace(':', ''), 16)); print('connected')
    try:
        l.pump(1.5)
        for a in sys.argv[1:]:
            c, _, p = a.partition(':')
            l.send(int(c, 16), bytes.fromhex(p)); l.pump(0.5)
    finally: l.close()
