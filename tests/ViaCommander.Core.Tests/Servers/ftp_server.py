"""Testovací FTP/FTPS server (pyftpdlib). Použitie: ftp_server.py <port> <koreň> <používateľ> <heslo> [cert.pem]"""
import sys, logging
from pyftpdlib.authorizers import DummyAuthorizer
from pyftpdlib.handlers import FTPHandler, TLS_FTPHandler
from pyftpdlib.servers import FTPServer

port, root, user, pwd = int(sys.argv[1]), sys.argv[2], sys.argv[3], sys.argv[4]
cert = sys.argv[5] if len(sys.argv) > 5 else None
auth = DummyAuthorizer()
auth.add_user(user, pwd, root, perm="elradfmwMT")
if cert:
    handler = TLS_FTPHandler
    handler.certfile = cert
    handler.tls_control_required = True
    handler.tls_data_required = True
else:
    handler = FTPHandler
handler.authorizer = auth
handler.passive_ports = range(port + 1, port + 40)
logging.disable(logging.CRITICAL)
server = FTPServer(("127.0.0.1", port), handler)
print("READY", flush=True)
server.serve_forever()
