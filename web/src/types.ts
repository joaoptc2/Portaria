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

export interface Office {
  id: string
  name: string
  floor: string | null
  room: string | null
  active: boolean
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
