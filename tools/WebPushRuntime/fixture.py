from pathlib import Path
import base64
import sys
import http_ece
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.hazmat.primitives.serialization import Encoding, PublicFormat

private = ec.derive_private_key(7, ec.SECP256R1())  # public synthetic test key only
auth = bytes(range(16))
encode = lambda b: base64.urlsafe_b64encode(b).decode("ascii").rstrip("=")
if sys.argv[1] == "keys":
    print(encode(private.public_key().public_bytes(Encoding.X962, PublicFormat.UncompressedPoint)))
    print(encode(auth))
    sender = ec.derive_private_key(13, ec.SECP256R1())
    print(encode(sender.public_key().public_bytes(Encoding.X962, PublicFormat.UncompressedPoint)))
    print(encode((13).to_bytes(32, "big")))
else:
    record = Path(sys.argv[2]).read_bytes()
    actual = http_ece.decrypt(record, private_key=private, auth_secret=auth, version="aes128gcm")
    assert actual == (b"ph-sync-v1\n1800000000\n00112233445566778899aabbccddeeff\n"
                      b"e9c8a9029eaa1ab3a145d034b96d3e0c1398d45542c9f8edcf1b50ce8c867bcb")
    print("PASS: independent http-ece decrypts exact authenticated PocketHub envelope")
