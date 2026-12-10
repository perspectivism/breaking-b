import { readSignIn } from './sign-in';

function page(content: string | null): Document {
  const document = new DOMParser().parseFromString(
    '<html><head></head><body></body></html>',
    'text/html',
  );
  if (content !== null) {
    const meta = document.createElement('meta');
    meta.name = 'breakingb-sign-in';
    meta.content = content;
    document.head.append(meta);
  }
  return document;
}

describe('readSignIn', () => {
  it('reads Entra sign-in from the page [IAM-01]', () => {
    const entra = {
      mode: 'entra',
      authority: 'https://login.microsoftonline.com/00000000-0000-0000-0000-000000000000',
      clientId: '00000000-0000-0000-0000-000000000001',
      scope: 'api://00000000-0000-0000-0000-000000000001/app.access',
    };
    expect(readSignIn(page(JSON.stringify(entra)))).toEqual(entra);
  });

  it('falls back to development sign-in without settings, or with incomplete or unreadable ones', () => {
    expect(readSignIn(page(null))).toEqual({ mode: 'development' });
    expect(readSignIn(page('{"mode":"entra"}'))).toEqual({ mode: 'development' });
    expect(readSignIn(page('not json'))).toEqual({ mode: 'development' });
  });
});
