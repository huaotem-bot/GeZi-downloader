# SPDX-License-Identifier: AGPL-3.0-or-later
"""Operator-only Quark QR enrollment; never exposes or persists plaintext credentials."""
import argparse
import asyncio
import json
import os
from pathlib import Path
import secrets
import subprocess
import time
from urllib.parse import urlencode
import uuid

import aiohttp
from yarl import URL

from core import BROWSER_UA, ShareError

AUTH = 'https://uop.quark.cn/cas/ajax/'
ACCOUNT = 'https://pan.quark.cn/account/info'
DRIVE = 'https://drive-pc.quark.cn/1/clouddrive/'


def poll_result(data):
    status = data.get('status')
    ticket = (data.get('data') or {}).get('members', {}).get('service_ticket')
    if status == 2000000 and isinstance(ticket, str) and ticket:
        return ticket
    if status == 50004001:
        return None
    if status in (50004002, 50004003):
        raise ShareError('qr_expired')
    raise ShareError('qr_confirmation_required_or_rejected')


def encrypt_credentials(credentials):
    result = subprocess.run(
        ['systemd-creds', 'encrypt', '--user', '--name=accounts', '-', '-'],
        input=json.dumps(credentials).encode(), capture_output=True, timeout=30)
    if result.returncode or not result.stdout:
        raise ShareError('credential_encryption_failed')
    return result.stdout


def save_new_credentials(path, credentials):
    # Exclusive create: re-enrollment must not silently replace another account.
    encrypted = encrypt_credentials(credentials)
    fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
    with os.fdopen(fd, 'wb') as output:
        output.write(encrypted)
        output.flush()
        os.fsync(output.fileno())


async def fetch(session, url, params):
    async with session.get(url, params=params, allow_redirects=False) as response:
        if response.status != 200:
            raise ShareError('login_http_' + str(response.status))
        raw = bytearray()
        async for chunk in response.content.iter_chunked(16384):
            raw.extend(chunk)
            if len(raw) > 262144:
                raise ShareError('login_response_too_large')
        try:
            data = json.loads(raw)
        except ValueError:
            raise ShareError('login_invalid_response') from None
        if not isinstance(data, dict):
            raise ShareError('login_invalid_response')
        return data


async def enroll(output, qr_path):
    import qrcode

    if output.exists() or output.is_symlink():
        raise ShareError('credential_output_exists')
    # Verify encrypted storage is available before asking the user to sign in.
    encrypt_credentials({})
    async with aiohttp.ClientSession(
        timeout=aiohttp.ClientTimeout(total=20),
        headers={'User-Agent': BROWSER_UA, 'Referer': 'https://pan.quark.cn/',
                 'Origin': 'https://pan.quark.cn'},
    ) as session:
        params = {'client_id': '532', 'v': '1.2', 'request_id': uuid.uuid4().hex}
        data = await fetch(session, AUTH + 'getTokenForQrcodeLogin', params)
        token = (data.get('data') or {}).get('members', {}).get('token')
        if data.get('status') != 2000000 or not isinstance(token, str) or not token:
            raise ShareError('qr_creation_rejected')
        url = 'https://su.quark.cn/4_eMHBJ?' + urlencode({
            'token': token, 'client_id': '532', 'ssb': 'weblogin', 'uc_param_str': '',
            'uc_biz_str': 'S:custom|OPT:SAREA@0|OPT:IMMERSIVE@1|OPT:BACK_BTN_STYLE@0'})
        fd = os.open(qr_path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, 'wb') as picture:
            qrcode.make(url).save(picture, format='PNG')
        print('qr_ready', flush=True)
        deadline = time.monotonic() + 180
        ticket = None
        while time.monotonic() < deadline:
            await asyncio.sleep(2)
            data = await fetch(session, AUTH + 'getServiceTicketByQrcodeToken',
                               {**params, 'token': token})
            ticket = poll_result(data)
            if ticket:
                break
        if not ticket:
            raise ShareError('qr_expired')
        await fetch(session, ACCOUNT, {'st': ticket, 'lw': 'scan'})
        data = await fetch(session, DRIVE + 'file/sort', {
            'pr': 'ucpro', 'fr': 'pc', 'pdir_fid': '0', '_page': 1, '_size': 1})
        if data.get('code') != 0 or not isinstance((data.get('data') or {}).get('list'), list):
            raise ShareError('account_validation_failed')
        cookies = session.cookie_jar.filter_cookies(URL(DRIVE))
        if not any(cookies.get(key) and cookies[key].value for key in ('__pus', '__puus')):
            raise ShareError('account_cookie_missing')
        cookie = '; '.join(f'{key}={value.value}' for key, value in cookies.items())
        save_new_credentials(output, {'server_token': secrets.token_urlsafe(48),
                                     'accounts': {'quark': {'cookie': cookie}}})
        print('account_validated_and_encrypted', flush=True)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--qr', type=Path, required=True)
    args = parser.parse_args()
    os.umask(0o077)
    try:
        asyncio.run(enroll(args.output, args.qr))
    except ShareError as exc:
        print(str(exc), flush=True)
        raise SystemExit(1) from None
    except (aiohttp.ClientError, asyncio.TimeoutError):
        print('login_network_unavailable', flush=True)
        raise SystemExit(1) from None
    except Exception:
        print('login_setup_failed', flush=True)
        raise SystemExit(1) from None


if __name__ == '__main__':
    main()
