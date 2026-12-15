// Narrow adapter types for the stable package, whose exports point to a missing declaration file.
declare module 'libavoid-js' {
  export interface AvoidPoint { x: number; y: number; }
  export interface AvoidPolygon { size(): number; get_ps(index: number): AvoidPoint; }
  export interface AvoidShape { }
  export interface AvoidPin { setExclusive(value: boolean): void; }
  export interface AvoidEnd { }
  export interface AvoidConnection { displayRoute(): AvoidPolygon; setRoutingType(type: number): void; setHateCrossings(value: boolean): void; }
  export interface AvoidRouter {
    setRoutingParameter(parameter: number, value: number): void;
    setRoutingOption(option: number, value: boolean): void;
    processTransaction(): void;
    moveShape(shape: AvoidShape, dx: number, dy: number): void;
  }
  export interface AvoidRuntime {
    Point: new (x: number, y: number) => AvoidPoint;
    Rectangle: new (topLeft: AvoidPoint, bottomRight: AvoidPoint) => AvoidPolygon;
    ShapeRef: new (router: AvoidRouter, polygon: AvoidPolygon, id: number) => AvoidShape;
    ShapeConnectionPin: new (shape: AvoidShape, classId: number, x: number, y: number, proportional: boolean, offset: number, directions: number) => AvoidPin;
    ConnEnd: new (shape: AvoidShape, classId: number) => AvoidEnd;
    ConnRef: new (router: AvoidRouter, source: AvoidEnd, target: AvoidEnd, id: number) => AvoidConnection;
    Router: new (flags: number) => AvoidRouter;
    destroy(object: object): void;
    OrthogonalRouting: number;
    ConnType_Orthogonal: number;
    ConnDirLeft: number; ConnDirRight: number; ConnDirUp: number; ConnDirDown: number;
    segmentPenalty: number; crossingPenalty: number; fixedSharedPathPenalty: number;
    idealNudgingDistance: number; shapeBufferDistance: number;
    nudgeOrthogonalSegmentsConnectedToShapes: number;
    penaliseOrthogonalSharedPathsAtConnEnds: number;
    nudgeOrthogonalTouchingColinearSegments: number;
    nudgeSharedPathsWithCommonEndPoint: number;
  }
  export const AvoidLib: { load(wasmPath?: string): Promise<void>; getInstance(): AvoidRuntime; };
}
