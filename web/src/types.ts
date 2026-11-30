export type Role = 'Admin' | 'Portaria' | 'Consultorio'

export interface Me {
  id: string
  username: string
  displayName: string
  role: Role
  officeId: string | null
  officeName: string | null
  buildingName: string
}

export type AccessRule = 'SingleUse' | 'ExitRelease'

export interface Office {
  id: string
  name: string
  floor: string | null
  room: string | null
  active: boolean
  rule: AccessRule
}

export interface User {
  id: string
  username: string
  displayName: string
  role: Role
  officeId: string | null
  officeName: string | null
  active: boolean
}

export type MessageKind = 'Text' | 'AccessRequest' | 'System'

export interface Message {
  id: number
  officeId: string
  kind: MessageKind
  body: string
  senderUserId: string | null
  senderName: string | null
  senderRole: Role | null
  accessRequestId: string | null
  createdAtUtc: string
}

export interface Conversation {
  officeId: string
  officeName: string
  floor: string | null
  room: string | null
  lastMessage: Message | null
  unread: number
  pendingRequests: number
}

export type RequestStatus = 'Pending' | 'Approved' | 'Denied' | 'Cancelled' | 'Expired' | 'AwaitingPhoto'
export type AccessStatus = 'NotSent' | 'Queued' | 'Scheduled' | 'Registering' | 'Registered' | 'Failed' | 'Revoked'

export interface AccessRequest {
  id: string
  officeId: string
  officeName: string
  floor: string | null
  room: string | null
  origin: 'Portaria' | 'PreRegistration'
  status: RequestStatus
  visitorName: string
  document: string | null
  phone: string | null
  notes: string | null
  hasPhoto: boolean
  validFromUtc: string
  validUntilUtc: string
  createdByName: string | null
  createdAtUtc: string
  decidedByName: string | null
  decidedAtUtc: string | null
  decisionNote: string | null
  accessStatus: AccessStatus
  accessMessage: string | null
  enteredAtUtc: string | null
  selfiePath: string | null
  rule: AccessRule
  exitReleasedAtUtc: string | null
  exitReleasedByName: string | null
  exitedAtUtc: string | null
}

export interface MessagesPage {
  messages: Message[]
  requests: AccessRequest[]
  hasMore: boolean
}

export interface BridgeStatus {
  connected: boolean
  lastSeenUtc: string | null
  pendingCommands: number
}

export interface PersonLookup {
  id: string
  cpf: string
  name: string
  phone: string | null
  photoDataUrl: string | null
  lastVisitAtUtc: string | null
}

export interface PersonRow {
  id: string
  cpf: string
  name: string
  phone: string | null
  hasPhoto: boolean
  createdAtUtc: string
  lastVisitAtUtc: string | null
  visits: number
}

export interface PersonDetail {
  id: string
  cpf: string
  name: string
  phone: string | null
  hasPhoto: boolean
  photoUpdatedAtUtc: string | null
  consentAtUtc: string | null
  createdAtUtc: string
  createdByName: string | null
  lastVisitAtUtc: string | null
  visits: { requestId: string; officeName: string; origin: string; status: string; createdAtUtc: string; enteredAtUtc: string | null; exitedAtUtc: string | null; createdByName: string | null; decidedByName: string | null }[]
  events: { direction: 'Entry' | 'Exit'; turnstileName: string | null; officeName: string; occurredAtUtc: string }[]
}

export interface RemoteTurnstile {
  id: string
  name: string
  ipAddress: string
  port: number
  serialNumber: string
  online: boolean
  lastSeenUtc: string | null
  lastError: string | null
}

export interface Turnstile {
  id: string
  name: string
  direction: 'Entry' | 'Exit'
  active: boolean
  ipAddress: string | null
  port: number | null
  serialNumber: string | null
  online: boolean | null
  lastSeenUtc: string | null
  lastError: string | null
}

export interface TurnstilesPage {
  bridgeOnline: boolean
  bridgeError: string | null
  items: Turnstile[]
  unlinked: RemoteTurnstile[]
}
