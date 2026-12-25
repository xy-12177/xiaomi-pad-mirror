"""Serve only the verified ScreenStream APK on the current laptop Wi-Fi for ten minutes."""
import hashlib
import ipaddress
import pathlib
import http.server
import threading
import time
import tkinter as tk
import sys
from tkinter import messagebox

HASH = '5e3cfc9d5ad3cb5a01c3f3c86d08bfeeed64258763eb1fda5ff50f24fb63c1a3'
FILENAME = 'ScreenStream-4.5.4.apk'
PRIVATE = [ipaddress.ip_network(x) for x in ['10.0.0.0/8','172.16.0.0/12','192.168.0.0/16']]

class Handler(http.server.BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def setup(self):
        self.request.settimeout(10)
        super().setup()

    def do_HEAD(self):
        self.respond(False)

    def do_GET(self):
        self.respond(True)

    def respond(self, body):
        srv=self.server
        client=ipaddress.ip_address(self.client_address[0])
        if (client not in srv.net or self.path not in ('/','/app.apk','/'+FILENAME)
            or self.headers.get('Host') != srv.host or time.monotonic()>=srv.expiry):
            self.send_error(404)
            return
        self.send_response(200)
        self.send_header('Content-Type','application/vnd.android.package-archive')
        self.send_header('Content-Length',str(len(srv.apk)))
        self.send_header('Content-Disposition','attachment; filename="'+FILENAME+'"')
        self.send_header('Cache-Control','no-store')
        self.send_header('X-Content-Type-Options','nosniff')
        self.send_header('Connection','close')
        self.end_headers()
        if body:
            try:
                self.wfile.write(srv.apk)
                self.wfile.flush()
                if client != srv.addr:
                    srv.sent.set()
            except OSError:
                pass

def make_server(address, prefix, test=False):
    addr=ipaddress.IPv4Address(address)
    if not any(addr in subnet for subnet in PRIVATE) and not (test and addr.is_loopback):
        raise ValueError('请连接个人热点或可信的家庭 Wi-Fi 后重试。')
    data=pathlib.Path(__file__).with_name(FILENAME).read_bytes()
    if hashlib.sha256(data).hexdigest()!=HASH:
        raise ValueError('安装包校验未通过，未启动传输。')
    network=ipaddress.IPv4Network((addr,max(16,int(prefix))),strict=False)
    try:
        srv=http.server.ThreadingHTTPServer((str(addr),0 if test else 8365),Handler)
    except OSError:
        srv=http.server.ThreadingHTTPServer((str(addr),0),Handler)
    srv.addr, srv.apk, srv.net=addr, data, network
    srv.host=str(addr)+':'+str(srv.server_port)
    srv.sent=threading.Event()
    srv.expiry=time.monotonic()+600
    return srv

def main():
    root=tk.Tk()
    root.withdraw()
    root.title('传送安装包 · 小米平板投屏')
    try:
        server=make_server(sys.argv[1],sys.argv[2])
    except (IndexError,ValueError,OSError) as error:
        messagebox.showerror('未启动传输',str(error))
        root.destroy()
        return
    root.resizable(False,False)
    root.configure(bg='#f4f7fc',padx=28,pady=24)
    def label(text,sz,fg='#1b3558'):
        element=tk.Label(root,bg='#f4f7fc',fg=fg,font=('Microsoft YaHei UI',sz),text=text)
        element.pack(pady=5)
        return element
    label('用平板浏览器打开下面的地址',14)
    label('http://'+server.host,21,'#1455c7')
    label('两台设备须连接同一个可信 Wi-Fi。仅提供 ScreenStream 4.5.4 安装包。',10)
    status=label('正在等待平板下载…',11)
    tk.Button(root,text='停止传输并关闭',font=('Microsoft YaHei UI',11),padx=14,pady=3,command=root.destroy).pack(pady=(8,0))
    root.update_idletasks()
    root.geometry('+%d+%d'%((root.winfo_screenwidth()-root.winfo_reqwidth())//2,(root.winfo_screenheight()-root.winfo_reqheight())//2))
    root.deiconify()
    def tick():
        now=time.monotonic()
        if server.sent.is_set():
            server.expiry=min(server.expiry,now+30)
        left=int(server.expiry-now)
        if left<=0:
            root.destroy()
            return
        status.configure(text=('已向局域网设备发出安装包' if server.sent.is_set() else '等待平板下载')+'   ·   %d 分 %02d 秒后关闭'%divmod(left,60))
        root.after(500,tick)
    threading.Thread(target=server.serve_forever,daemon=True).start()
    tick()
    try:
        root.mainloop()
    finally:
        server.shutdown()
        server.server_close()

if __name__=='__main__':
    main()
