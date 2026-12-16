# SPDX-License-Identifier: AGPL-3.0-or-later
import asyncio
import json
from pathlib import Path
import sys

import pytest

sys.path.insert(0, str(Path(__file__).parent))
from core import Adapter, ShareError, https_link, parse_share, private_config
from server import create_app


@pytest.mark.parametrize('host,provider', [
    ('pan.quark.cn', 'quark'), ('drive.uc.cn', 'uc'), ('www.alipan.com', 'aliyun'),
    ('www.aliyundrive.com', 'aliyun'), ('pan.xunlei.com', 'xunlei'), ('pan.baidu.com', 'baidu')])
def test_parse_provider(host, provider):
    result = parse_share(f'分享： https://{host}/s/1abcdef?pwd=1234 提取码：1234')
    assert result == {'provider': provider, 'id': '1abcdef', 'parent': '', 'password': '1234'}


@pytest.mark.parametrize('text', [
    'https://pan.quark.cn.evil.example/s/abcd', 'https://pan.quark.cn@evil.example/s/abcd',
    'https://evil.example/?u=https://pan.quark.cn/s/abcd',
    'http://pan.quark.cn/s/abcd', 'https://pan.quark.cn:444/s/abcd',
    'https://pan.quark.cn/s/abcd/../../etc',
    'https://pan.quark.cn/s/abcd?pwd=1234 提取码:5678',
    'https://pan.quark.cn/s/abcd?pwd=1234&pwd=5678',
    'https://pan.quark.cn/s/abcd https://drive.uc.cn/s/abcd',
    'https://pan.baidu.com/s/abcdef',
])
def test_reject_ambiguous_or_untrusted_share(text):
    with pytest.raises(ShareError):
        parse_share(text)


def test_bare_share_and_subdirectory():
    assert parse_share('pan.quark.cn/s/pwd1234/child')['password'] == ''
    assert parse_share('pan.quark.cn/s/pwd1234/child')['parent'] == 'child'


@pytest.mark.parametrize('url', ['http://example.com/file', 'https://localhost/file',
    'https://127.0.0.1/file', 'https://[::1]/file', 'https://user:secret@example.com/file',
    'file:///etc/passwd', 'https://example.com:8443/file'])
def test_untrusted_download_link(url):
    with pytest.raises(ShareError):
        https_link(url)


def test_private_config(tmp_path):
    path = tmp_path / 'config.json'
    path.write_text('{}')
    path.chmod(0o644)
    with pytest.raises(ShareError):
        private_config(str(path))
    path.chmod(0o600)
    assert private_config(str(path)) == {}
    link = tmp_path / 'link'
    link.symlink_to(path)
    with pytest.raises(OSError):
        private_config(str(link))


@pytest.mark.asyncio
@pytest.mark.parametrize('provider,host', [('quark', 'pan.quark.cn'), ('uc', 'drive.uc.cn')])
async def test_quark_uc_flow(provider, host):
    calls = []
    async def request(p, method, path, **kwargs):
        calls.append((p, method, path, kwargs))
        assert p == provider
        if path.endswith('/token'):
            return {'data': {'stoken': 'secret-share-token'}}
        if path.endswith('/download'):
            assert kwargs['body']['fids_token'] == ['secret-file-token']
            return {'data': [{'fid': 'one', 'download_url': 'https://cdn.example.com/file'}]}
        assert method == ('GET' if provider == 'quark' else 'POST')
        result = {'data': {'list': [{'fid': 'one', 'file_name': '文档.pdf', 'file_type': 1,
                                  'size': 3, 'share_fid_token': 'secret-file-token'}]},
                'metadata': {'_total': 1}}
        if provider == 'uc':
            result = {'data': {'detail_info': result['data']},
                      'metadata': {'detail_meta': result['metadata']}}
        return result
    adapter = Adapter({'accounts': {provider: {'cookie': 'secret-cookie'}}}, request)
    result = await adapter.list_share(f'https://{host}/s/abcdef')
    assert result['complete'] is True
    assert 'secret' not in json.dumps(result)
    link = await adapter.link(result['reference'], 'one')
    assert link['downloaded'] is False
    assert link['url'] == 'https://cdn.example.com/file'
    with pytest.raises(ShareError, match='file_not_in_listing'):
        await adapter.link(result['reference'], 'other')
    assert all('save' not in c[2] and 'delete' not in c[2] for c in calls)


@pytest.mark.asyncio
async def test_uc_nested_total_requires_next_page():
    async def request(provider, method, path, **kwargs):
        if path.endswith('/token'):
            return {'data': {'stoken': 'token'}}
        page = kwargs['body']['_page']
        return {'data': {'detail_info': {'list': [
            {'fid': str(page), 'file_name': str(page), 'file_type': 1}]}},
            'metadata': {'detail_meta': {'_total': 2}}}
    result = await Adapter({}, request).list_share('https://drive.uc.cn/s/abcdef')
    assert result['total'] == 2
    assert [item['id'] for item in result['items']] == ['1', '2']


@pytest.mark.asyncio
async def test_aliyun_pages_and_directory():
    calls = []
    async def request(p, method, path, **kwargs):
        calls.append((path, kwargs))
        if path.endswith('get_share_token'):
            return {'share_token': 'token'}
        assert path == '/adrive/v2/file/list_by_share'
        body = kwargs['body']
        assert body['parent_file_id'] == 'root'
        if not body['marker']:
            return {'items': [{'file_id': 'a', 'name': 'A', 'type': 'file', 'size': 1}], 'next_marker': 'next'}
        return {'items': [{'file_id': 'b', 'name': 'B', 'type': 'folder'}], 'next_marker': ''}
    adapter = Adapter({}, request)
    result = await adapter.list_share('https://www.alipan.com/s/abcdef')
    assert len(result['items']) == 2
    assert result['items'][1]['is_dir'] is True
    with pytest.raises(ShareError, match='select_a_file'):
        await adapter.link(result['reference'], 'b')
    with pytest.raises(ShareError, match='login_required'):
        await adapter.link(result['reference'], 'a')


@pytest.mark.asyncio
async def test_xunlei_token_child_and_direct_link():
    calls = []
    async def request(p, method, path, **kw):
        calls.append((path, kw))
        if path.endswith('/detail'):
            assert kw['query']['pass_code_token'] == 'verified'
            return {'files': [{'id': 'f', 'name': 'video.mp4', 'kind': 'drive#file',
                               'size': '42', 'web_content_link': 'https://cdn.example.com/f'}]}
        return {'pass_code_token': 'verified', 'files': [
            {'id': 'folder', 'name': 'Folder', 'kind': 'drive#folder', 'size': '0'}]}
    adapter = Adapter({'accounts': {'xunlei': {'device_id': 'device'}}}, request)
    listing = await adapter.list_share('https://pan.xunlei.com/s/abcdef')
    child = await adapter.browse(listing['reference'], 'folder')
    link = await adapter.link(child['reference'], 'f')
    assert link['url'].endswith('/f')
    assert all('restore' not in c[0] for c in calls)


@pytest.mark.asyncio
async def test_xunlei_password_error_not_empty_directory():
    async def request(*args, **kwargs):
        return {'share_status': 'PASS_CODE_ERROR', 'files': []}
    adapter = Adapter({'accounts': {'xunlei': {'device_id': 'device'}}}, request)
    with pytest.raises(ShareError, match='passcode'):
        await adapter.list_share('https://pan.xunlei.com/s/abcdef')


@pytest.mark.asyncio
async def test_pagination_failure_no_partial_success():
    async def request(p, method, path, **kwargs):
        if path.endswith('get_share_token'):
            return {'share_token': 'token'}
        return {'items': [{'file_id': 'a', 'name': 'A', 'type': 'file'}], 'next_marker': 'same'}
    adapter = Adapter({}, request)
    with pytest.raises(ShareError, match='pagination_stalled'):
        await adapter.list_share('https://www.alipan.com/s/abcdef')
    assert not adapter.cache


@pytest.mark.asyncio
async def test_missing_list_is_not_empty():
    async def request(p, method, path, **kwargs):
        return {'share_token': 'token'} if path.endswith('get_share_token') else {}
    with pytest.raises(ShareError, match='file_list_missing'):
        await Adapter({}, request).list_share('https://www.alipan.com/s/abcdef')


@pytest.mark.asyncio
async def test_baidu_no_network():
    async def request(*args, **kwargs):
        pytest.fail('Baidu must keep its existing flow')
    result = await Adapter({}, request).list_share('https://pan.baidu.com/s/1abcdef')
    assert result['status'] == 'use_existing_baidu_workflow'


@pytest.mark.asyncio
async def test_openlist_existing_config_and_containment(tmp_path):
    config = tmp_path / 'openlist.json'
    config.write_text(json.dumps({'openlist_user': 'u', 'openlist_pass': 'secret',
                                 'openlist_pan_path': '/百度'}))
    config.chmod(0o600)
    calls = []
    async def request(p, method, path, **kwargs):
        calls.append((path, kwargs))
        if path.endswith('/login'):
            return {'data': {'token': 'secret-token'}}
        if path.endswith('/get'):
            return {'data': {'name': '书.pdf', 'is_dir': False, 'raw_url': 'https://cdn.example.com/f'}}
        assert kwargs['body']['path'] == '/百度/课程'
        return {'data': {'total': 1, 'content': [{'name': '书.pdf', 'size': 100, 'is_dir': False}]}}
    adapter = Adapter({'openlist_config': str(config), 'openlist_mounts': {'baidu': '$baidu'}}, request)
    with pytest.raises(ShareError, match='mount_not_allowed'):
        await adapter.list_openlist('admin')
    with pytest.raises(ShareError, match='invalid_path'):
        await adapter.list_openlist('baidu', '../private')
    listing = await adapter.list_openlist('baidu', '/课程')
    assert 'secret' not in json.dumps(listing)
    await adapter.link(listing['reference'], '1')
    assert calls[-1][1]['body']['path'] == '/百度/课程/书.pdf'
    assert all('/admin/' not in c[0] for c in calls)


@pytest.mark.asyncio
async def test_expiry_and_no_transfer_fallback():
    adapter = Adapter({})
    record = adapter.remember({'provider': 'xunlei'}, [
        {'id': 'f', 'name': 'F', 'is_dir': False, 'size': 1, '_raw': {}}])
    with pytest.raises(ShareError, match='no_transfer'):
        await adapter.link(record['reference'], 'f')
    adapter.cache[record['reference']]['expires'] = 0
    with pytest.raises(ShareError, match='expired'):
        await adapter.link(record['reference'], 'f')


@pytest.mark.asyncio
async def test_http_auth_before_mcp():
    app = create_app({'server_token': 'x' * 32})
    sent = []
    async def send(message):
        sent.append(message)
    async def receive():
        return {'type': 'http.request', 'body': b''}
    await app({'type': 'http', 'headers': []}, receive, send)
    assert sent[0]['status'] == 401


def test_empty_server_token_refused():
    with pytest.raises(ShareError, match='server_token_required'):
        create_app({})

@pytest.mark.asyncio
async def test_real_http_transport_errors_and_redirect_no_leak(monkeypatch):
    from aiohttp import web
    from aiohttp.test_utils import TestServer
    import core
    calls = []
    async def endpoint(request):
        calls.append(request.path)
        if request.path == '/redirect':
            return web.Response(status=302, headers={'Location': '/sink'})
        if request.path == '/bad':
            return web.json_response({'code': 401, 'message': 'secret-cookie'})
        if request.path == '/html':
            return web.Response(text='<html>secret-token</html>')
        if request.path == '/large':
            return web.Response(body=b'x' * (core.MAX_BODY + 1))
        return web.json_response({'code': 200, 'data': {'ok': True}})
    app = web.Application()
    app.router.add_route('*', '/{path}', endpoint)
    server = TestServer(app)
    await server.start_server()
    monkeypatch.setitem(core.BASES, 'quark', str(server.make_url('/')).rstrip('/'))
    adapter = Adapter({'accounts': {'quark': {'cookie': 'secret-cookie'}}})
    try:
        assert (await adapter.request('quark', 'GET', '/ok'))['data']['ok']
        for path, error in [('/redirect', 'provider_http_error'), ('/bad', 'provider_rejected_request'),
                            ('/html', 'provider_unavailable'), ('/large', 'response_too_large')]:
            with pytest.raises(ShareError, match=error) as exc:
                await adapter.request('quark', 'GET', path)
            assert 'secret' not in str(exc.value)
        assert '/sink' not in calls
    finally:
        await server.close()


@pytest.mark.asyncio
async def test_mcp_real_transport_discovery_and_call(tmp_path):
    import socket
    import subprocess
    import httpx
    from mcp import ClientSession
    from mcp.client.streamable_http import streamable_http_client
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        port = sock.getsockname()[1]
    config = tmp_path / 'server.json'
    credentials = tmp_path / 'runtime-credentials.json'
    credentials.write_text(json.dumps({'server_token': 'test-only-' * 4}))
    credentials.chmod(0o600)
    config.write_text(json.dumps({'credentials_file': str(credentials)}))
    config.chmod(0o600)
    process = subprocess.Popen([sys.executable, str(Path(__file__).with_name('server.py')),
                                '--config', str(config), '--port', str(port)],
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    url = f'http://127.0.0.1:{port}/mcp'
    try:
        async with httpx.AsyncClient() as client:
            for _ in range(100):
                try:
                    response = await client.get(url)
                    assert response.status_code == 401
                    break
                except httpx.ConnectError:
                    await asyncio.sleep(.05)
            else:
                pytest.fail('server did not start')
        async with httpx.AsyncClient(headers={'Authorization': 'Bearer ' + 'test-only-' * 4}) as http:
            async with streamable_http_client(url, http_client=http) as (read, write, _):
                async with ClientSession(read, write) as session:
                    await session.initialize()
                    listing = await session.list_tools()
                    assert {t.name for t in listing.tools} == {
                        'netdisk_list_share', 'netdisk_browse', 'netdisk_get_link', 'netdisk_openlist_files',
                        'netdisk_listing_page'}
                    result = await session.call_tool('netdisk_list_share', {
                        'text': 'https://pan.baidu.com/s/1abcdef'})
                    assert not result.isError
                    assert 'use_existing_baidu_workflow' in result.content[0].text
                    failed = await session.call_tool('netdisk_list_share', {'text': 'invalid'})
                    assert 'one_share_required' in failed.content[0].text
    finally:
        process.terminate()
        process.wait(timeout=10)


def test_listing_pages_do_not_silently_drop_items():
    adapter = Adapter({})
    first = adapter.remember({'provider': 'quark'}, [
        {'id': str(n), 'name': '文' * 255, 'is_dir': False, 'size': 0, '_raw': {}}
        for n in range(25)])
    assert first['has_more'] and first['total'] == 25
    assert len(first['items']) == 10
    assert len(json.dumps(first, ensure_ascii=False)) < 8000
    last = adapter.listing_page(first['reference'], 3)
    assert not last['has_more'] and len(last['items']) == 5


@pytest.mark.asyncio
async def test_transient_reads_retry_but_login_does_not(monkeypatch):
    attempts = []
    async def no_wait(_):
        pass
    monkeypatch.setattr(asyncio, 'sleep', no_wait)
    async def transient(*args, **kwargs):
        attempts.append(1)
        if len(attempts) < 3:
            raise ShareError('provider_temporarily_unavailable')
        return {'ok': True}
    adapter = Adapter({}, transient)
    assert (await adapter.request('uc', 'GET', '/test'))['ok']
    assert len(attempts) == 3
    attempts.clear()
    async def expired(*args, **kwargs):
        attempts.append(1)
        raise ShareError('login_or_verification_required')
    adapter.request_override = expired
    with pytest.raises(ShareError):
        await adapter.request('uc', 'GET', '/test')
    assert len(attempts) == 1


@pytest.mark.asyncio
async def test_aliyun_direct_link_uses_original_share_token():
    async def request(provider, method, path, **kwargs):
        assert provider == 'aliyun'
        if path.endswith('get_share_token'):
            return {'share_token': 'pair-token'}
        if path.endswith('list_by_share'):
            return {'items': [{'file_id': 'f', 'name': 'F', 'type': 'file', 'size': 1}]}
        assert path.endswith('get_share_link_download_url')
        assert kwargs['headers']['x-share-token'] == 'pair-token'
        assert kwargs['body'] == {'share_id': 'abcdef', 'file_id': 'f', 'expire_sec': 600}
        return {'url': 'https://cdn.example.com/f'}
    adapter = Adapter({'accounts': {'aliyun': {'access_token': 'secret'}}}, request)
    listing = await adapter.list_share('https://www.alipan.com/s/abcdef')
    assert (await adapter.link(listing['reference'], 'f'))['url'].endswith('/f')
