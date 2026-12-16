# SPDX-License-Identifier: AGPL-3.0-or-later
from pathlib import Path
import sys
from types import SimpleNamespace

import pytest

sys.path.insert(0, str(Path(__file__).parent))
import quark_login as login
from core import ShareError


def test_poll_states():
    assert login.poll_result({'status': 50004001, 'data': None}) is None
    assert login.poll_result({'status': 2000000, 'data': {
        'members': {'service_ticket': 'ticket'}}}) == 'ticket'
    for status in (50004002, 50004003):
        with pytest.raises(ShareError, match='qr_expired'):
            login.poll_result({'status': status})
    with pytest.raises(ShareError, match='confirmation_required_or_rejected'):
        login.poll_result({'status': 123, 'data': {'members': {'service_ticket': 'bad'}}})


def test_encrypted_only_exclusive_storage(monkeypatch, tmp_path):
    calls = []
    def run(command, **kwargs):
        calls.append((command, kwargs))
        return SimpleNamespace(returncode=0, stdout=b'encrypted')
    monkeypatch.setattr(login.subprocess, 'run', run)
    path = tmp_path / 'account.cred'
    login.save_new_credentials(path, {'cookie': 'private'})
    assert path.read_bytes() == b'encrypted'
    assert path.stat().st_mode & 0o777 == 0o600
    assert 'private' not in str(calls[0][0])
    assert b'private' in calls[0][1]['input']
    with pytest.raises(FileExistsError):
        login.save_new_credentials(path, {})
    assert path.read_bytes() == b'encrypted'


def test_encryption_failure_never_falls_back(monkeypatch, tmp_path):
    monkeypatch.setattr(login.subprocess, 'run', lambda *a, **kw:
                        SimpleNamespace(returncode=1, stdout=b''))
    path = tmp_path / 'account.cred'
    with pytest.raises(ShareError, match='credential_encryption_failed'):
        login.save_new_credentials(path, {'cookie': 'private'})
    assert not path.exists()


@pytest.mark.asyncio
@pytest.mark.parametrize('valid', [True, False])
async def test_enrollment_requires_account_validation(monkeypatch, tmp_path, valid):
    from http.cookies import SimpleCookie

    class Session:
        cookie_jar = SimpleNamespace(filter_cookies=lambda url: SimpleCookie('__puus=private'))
        async def __aenter__(self):
            return self
        async def __aexit__(self, *args):
            pass

    calls, stored = [], []
    async def fetch(session, url, params):
        calls.append(url)
        if url.endswith('getTokenForQrcodeLogin'):
            return {'status': 2000000, 'data': {'members': {'token': 'qr-token'}}}
        if url.endswith('getServiceTicketByQrcodeToken'):
            assert params['client_id'] == '532'
            return {'status': 2000000, 'data': {'members': {'service_ticket': 'ticket'}}}
        if url == login.ACCOUNT:
            return {'success': True}
        assert url == login.DRIVE + 'file/sort'
        return {'code': 0 if valid else 401, 'data': {'list': []}}

    async def sleep(seconds):
        pass

    monkeypatch.setattr(login.aiohttp, 'ClientSession', lambda **kw: Session())
    monkeypatch.setattr(login, 'fetch', fetch)
    monkeypatch.setattr(login.asyncio, 'sleep', sleep)
    monkeypatch.setattr(login, 'encrypt_credentials', lambda credentials: b'encrypted')
    monkeypatch.setattr(login, 'save_new_credentials', lambda *args: stored.append(args))
    monkeypatch.setitem(sys.modules, 'qrcode', SimpleNamespace(make=lambda url:
        SimpleNamespace(save=lambda file, **kw: file.write(b'qr-image'))))
    if valid:
        await login.enroll(tmp_path / 'accounts.cred', tmp_path / 'qr.png')
        assert stored[0][1]['accounts']['quark']['cookie'] == '__puus=private'
    else:
        with pytest.raises(ShareError, match='account_validation_failed'):
            await login.enroll(tmp_path / 'accounts.cred', tmp_path / 'qr.png')
        assert not stored
    assert len(calls) == 4
