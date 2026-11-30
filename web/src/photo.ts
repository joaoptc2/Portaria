/**
 * Reduz a foto antes de enviar (celular tira 4000 px / 5 MB). O servidor facial converte para
 * 480×640 de qualquer forma; 1280 px no lado maior sobra qualidade e corta o envio para ~300 KB.
 */
export async function shrinkPhoto(source: Blob, maxSide = 1280, quality = 0.88): Promise<Blob> {
  const bitmap = await loadBitmap(source)
  const scale = Math.min(1, maxSide / Math.max(bitmap.width, bitmap.height))
  const w = Math.round(bitmap.width * scale)
  const h = Math.round(bitmap.height * scale)
  const canvas = document.createElement('canvas')
  canvas.width = w
  canvas.height = h
  const ctx = canvas.getContext('2d')!
  ctx.fillStyle = '#fff'
  ctx.fillRect(0, 0, w, h)
  ctx.drawImage(bitmap, 0, 0, w, h)
  if ('close' in bitmap) (bitmap as ImageBitmap).close()
  return await new Promise<Blob>((resolve, reject) =>
    canvas.toBlob((b) => (b ? resolve(b) : reject(new Error('Falha ao preparar a foto.'))), 'image/jpeg', quality))
}

async function loadBitmap(source: Blob): Promise<ImageBitmap | HTMLImageElement> {
  if ('createImageBitmap' in window) {
    try { return await createImageBitmap(source, { imageOrientation: 'from-image' }) } catch { /* cai no <img> */ }
  }
  return await new Promise((resolve, reject) => {
    const img = new Image()
    img.onload = () => resolve(img)
    img.onerror = () => reject(new Error('Arquivo de imagem inválido.'))
    img.src = URL.createObjectURL(source)
  })
}
