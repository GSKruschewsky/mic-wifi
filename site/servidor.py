"""Coloca o site do Alô no ar.

  python servidor.py          só neste computador
  python servidor.py --rede   também para os outros aparelhos da rede (o Firewall precisa permitir)

Só entrega os arquivos listados abaixo, nada mais da pasta. Os downloads saem direto de "pronto",
então são sempre a última versão compilada.
"""
import socket
import sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

SITE = Path(__file__).resolve().parent
PROJETO = SITE.parent
PORTA = 80
NA_REDE = '--rede' in sys.argv
ARQUIVOS = {
    '/': (SITE / 'index.html', 'text/html; charset=utf-8'),
    '/site.css': (SITE / 'site.css', 'text/css; charset=utf-8'),
    '/site.js': (SITE / 'site.js', 'text/javascript; charset=utf-8'),
    '/qr.js': (SITE / 'qr.js', 'text/javascript; charset=utf-8'),
    '/favicon.ico': (PROJETO / 'windows' / 'alo.ico', 'image/x-icon'),
    '/baixar/Alo.apk': (PROJETO / 'pronto' / 'Alo.apk', 'application/vnd.android.package-archive'),
    '/baixar/Alo.exe': (PROJETO / 'pronto' / 'Alo.exe', 'application/octet-stream'),
}


def endereco():
    """Endereço deste PC na rede local. O connect em UDP não envia nada, só escolhe a placa de rede."""
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
        try:
            s.connect(('192.168.0.1', 9))
            ip = s.getsockname()[0]
        except OSError:
            ip = '127.0.0.1'
    return f'http://{ip}{"" if PORTA == 80 else f":{PORTA}"}/'


class Pedido(BaseHTTPRequestHandler):
    server_version, sys_version = 'Alo', ''
    timeout = 20

    def handle(self):
        try:
            super().handle()
        except ConnectionError:
            pass                                    # a pessoa fechou a página no meio

    def do_GET(self):
        self.responder(True)

    def do_HEAD(self):
        self.responder(False)

    def responder(self, com_corpo):
        caminho = self.path.split('?')[0]
        if caminho == '/endereco' and NA_REDE:      # sem --rede o celular não alcança: a página esconde o QR
            corpo, tipo = endereco().encode(), 'text/plain; charset=utf-8'
        elif caminho in ARQUIVOS:
            arquivo, tipo = ARQUIVOS[caminho]
            try:
                corpo = arquivo.read_bytes()
            except OSError:
                return self.send_error(404)
        else:
            return self.send_error(404)
        self.send_response(200)
        self.send_header('Content-Type', tipo)
        self.send_header('Content-Length', str(len(corpo)))
        self.send_header('Cache-Control', 'no-cache')
        self.send_header('X-Content-Type-Options', 'nosniff')
        if caminho.startswith('/baixar/'):
            self.send_header('Content-Disposition', f'attachment; filename="{caminho.rsplit("/", 1)[1]}"')
        self.end_headers()
        if com_corpo:
            self.wfile.write(corpo)

    def log_message(self, formato, *args):
        cabecalhos = getattr(self, 'headers', None)  # ainda não existe se a conexão veio vazia
        quem = 'celular' if cabecalhos and 'Android' in cabecalhos.get('User-Agent', '') else 'outro'
        print(f'{self.log_date_time_string()} {self.client_address[0]} ({quem}) {formato % args}', flush=True)


if __name__ == '__main__':
    servidor = ThreadingHTTPServer(('0.0.0.0' if NA_REDE else '127.0.0.1', PORTA), Pedido)
    print('Site no ar:', endereco() if NA_REDE else 'http://localhost/ (só neste computador)', flush=True)
    try:
        servidor.serve_forever()
    except KeyboardInterrupt:
        pass
