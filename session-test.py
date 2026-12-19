"""Loopback-only Cast v2 peer for testing HubDesk without a physical display."""
import datetime as dt, json, os, pathlib, socket, ssl, struct, subprocess, tempfile, time, urllib.request, urllib.error
import websocket
from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import rsa
def context():
    key=rsa.generate_private_key(public_exponent=65537,key_size=2048)
    name=x509.Name([x509.NameAttribute(x509.NameOID.COMMON_NAME,"HubDesk simulated display")])
    now=dt.datetime.now(dt.timezone.utc)
    cert=x509.CertificateBuilder().subject_name(name).issuer_name(name).public_key(key.public_key()).serial_number(x509.random_serial_number()).not_valid_before(now-dt.timedelta(minutes=1)).not_valid_after(now+dt.timedelta(minutes=20)).sign(key,hashes.SHA256())
    sslcontext=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    with tempfile.TemporaryDirectory() as directory:
        pem=pathlib.Path(directory)/"mock.pem"
        pem.write_bytes(key.private_bytes(serialization.Encoding.PEM,serialization.PrivateFormat.PKCS8,serialization.NoEncryption())+cert.public_bytes(serialization.Encoding.PEM))
        sslcontext.load_cert_chain(pem)
    return sslcontext
def integer(v):
    return bytes([v]) if v<128 else bytes([(v&127)|128])+integer(v>>7)
def pack(i,v):
    v=v.encode()
    return bytes([i*8+2])+integer(len(v))+v
def send(ns,obj):
    data=b'\x08\0'+pack(2,'receiver-0')+pack(3,sender)+pack(4,'urn:x-cast:com.google.cast.'+ns)+b'\x28\0'+pack(6,json.dumps(obj))
    tls.sendall(struct.pack('!I',len(data))+data)
def receive():
    def take(n):
        b=b''
        while len(b)<n:
            chunk=tls.recv(n-len(b))
            if not chunk:raise EOFError()
            b+=chunk
        return b
    data=iter(take(struct.unpack('!I',take(4))[0]))
    def number():
        v=next(data)
        return v if v<128 else (v&127)+128*number()
    fields={}
    for tag in data:
        if tag%8==0:fields[tag//8]=number()
        else:fields[tag//8]=bytes(next(data) for _ in range(number())).decode()
    return fields[2],fields[3],fields[4],json.loads(fields[6])
import sys
mode=sys.argv[1] if len(sys.argv)>1 else "cancel"
assert mode in ("extend","mirror","cancel","stop","video")
ctx=context()
with socket.socket() as server:
    server.setsockopt(socket.SOL_SOCKET,socket.SO_REUSEADDR,1)
    server.bind(('127.0.0.1',48009));server.listen(1);server.settimeout(10)
    proc=subprocess.Popen([r'bin\Debug\net8.0-windows\win-x64\HubDesk.exe','--peer',mode],stdout=subprocess.PIPE,text=True)
    try:
        peer,_=server.accept();peer.settimeout(16)
        with ctx.wrap_socket(peer,server_side=True) as tls:
            sender,dest,ns,body=receive()
            assert dest=='receiver-0' and body['type']=='CONNECT'
            launch=receive()[3]
            assert launch['type']=='LAUNCH' and launch['appId']=='84912283'
            send('receiver',{'type':'RECEIVER_STATUS','status':{'applications':[dict(appId='84912283',transportId='link',sessionId='session')]}})
            assert receive()[1]=='link'
            _,dest,namespace,payload=receive()
            assert namespace=='urn:x-cast:com.madmod.dashcast' and payload['force']
            base,token=payload['url'].split('/receiver#')
            assert base.startswith('http://127.0.0.1:')
            assert b'HubDesk receiver' in urllib.request.urlopen(base+'/receiver').read()
            try: urllib.request.urlopen(base+'/');raise AssertionError()
            except urllib.error.HTTPError as e:assert e.code==404
            if mode=='video':
                with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as profile:
                    chrome=os.path.join(os.environ['PROGRAMFILES'],'Google','Chrome','Application','chrome.exe')
                    browser=subprocess.Popen([chrome,'--headless=new','--no-first-run','--disable-background-networking','--disable-extensions','--user-data-dir='+profile,payload['url']],creationflags=subprocess.CREATE_NO_WINDOW,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
                    try:time.sleep(10)
                    finally:browser.terminate();browser.wait()
            elif mode!='cancel':
                ws=websocket.create_connection(base.replace('http:','ws:')+'/feed',timeout=18)
                ws.send(token);assert not json.loads(ws.recv())['touch']
                ws.send('ready')
                frames=5 if mode=='stop' else 10
                for i in range(frames):
                    jpg=ws.recv();assert jpg[:2]==b'\xff\xd8' and jpg[-2:]==b'\xff\xd9'
                    ws.send('ack')
                print(frames,'valid JPEGs received in memory')
                if mode!='stop':ws.close(timeout=1)
            while True:
                msg=receive()[3]
                if msg['type']=='STOP':break
                assert msg['type']=='PING'
    finally:
        proc.wait(timeout=30)
        log=proc.stdout.read()
        print(log)
        assert proc.returncode==0 and 'Session cleanup verified' in log
        if mode in ('extend','stop'):assert 'owned=True' in log
        if mode=='cancel':assert 'Selected' not in log
        if mode=='video':assert '1920x1080 owned=True' in log and 'decoded FPS' in log
