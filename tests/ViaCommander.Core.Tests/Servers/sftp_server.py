"""Testovací SFTP server (asyncssh). Použitie: sftp_server.py <port> <koreň> <používateľ> <heslo>"""
import sys, asyncio, asyncssh, logging

port, root, user, pwd = int(sys.argv[1]), sys.argv[2], sys.argv[3], sys.argv[4]

class Server(asyncssh.SSHServer):
    def password_auth_supported(self): return True
    def validate_password(self, username, password): return username == user and password == pwd
    def begin_auth(self, username): return True

async def main():
    logging.disable(logging.CRITICAL)
    key = asyncssh.generate_private_key("ssh-rsa", key_size=2048)
    await asyncssh.listen("127.0.0.1", port, server_factory=Server, server_host_keys=[key],
                          sftp_factory=lambda chan: asyncssh.SFTPServer(chan, chroot=root.encode()))
    print("READY", flush=True)
    await asyncio.Event().wait()

asyncio.run(main())
