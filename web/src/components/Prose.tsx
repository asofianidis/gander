import Markdown from 'react-markdown'
import remarkGfm from 'remark-gfm'

// react-markdown escapes raw HTML, which matters because this text comes from a model reading untrusted code.
// Images are dropped so that text cannot load anything from another server.
export const Prose = ({ children }: { children: string }) => (
  <div className="markdown"><Markdown remarkPlugins={[remarkGfm]} disallowedElements={['img']}>{children}</Markdown></div>
)
