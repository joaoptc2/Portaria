/**
 * Qual conversa está aberta na tela agora. Os avisos de mensagem nova (dentro do app) não
 * aparecem para a conversa que a pessoa já está vendo.
 */
let current: string | null = null
export const setActiveOffice = (officeId: string | null) => { current = officeId }
export const isViewingOffice = (officeId: string) => current === officeId && document.visibilityState === 'visible'
